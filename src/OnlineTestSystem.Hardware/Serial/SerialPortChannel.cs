using System.IO.Ports;

namespace OnlineTestSystem.Hardware.Serial;

public sealed class SerialPortChannel : ISerialChannel, ISerialProbeChannel
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private SerialPort? _port;

    /// <summary>
    /// 打开状态的镜像值。<see cref="_port"/> 会被 Open/Close 整体替换，
    /// 在锁外直接读 <c>_port?.IsOpen</c> 可能读到「已经 Dispose 的实例」或半更新的引用；
    /// 这里用 volatile 字段缓存，读写都是原子的。
    /// </summary>
    private volatile bool _isOpen;

    public bool IsOpen => _isOpen;
    public string PortName { get; private set; } = string.Empty;

    public event Action<string>? RawFrameLogged;

    public async Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            CloseInternal();
            PortName = portName;
            _port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = 1000,
                WriteTimeout = 1000,
                NewLine = "\r\n",
                // VB6 四个 MSComm 全部 DTREnable = -1 'True（frmMain.frm:331/339/347/355、
                // frmDebug.frm:185/248/375/512）。不少 RS232/RS485 转换器靠 DTR 给收发器供电
                // 或做方向控制，.NET 默认 false 会导致换平台后整机通讯不上。
                DtrEnable = true,
                // VB6 未启用 RTS（MSComm 默认 False），保持一致
                RtsEnable = false
            };
            _port.Open();
            _isOpen = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task CloseAsync()
    {
        await _lock.WaitAsync();
        try
        {
            CloseInternal();
        }
        finally
        {
            _lock.Release();
        }
    }

    private void CloseInternal()
    {
        _isOpen = false;

        if (_port == null) return;

        try
        {
            if (_port.IsOpen) _port.Close();
        }
        catch (Exception ex)
        {
            // 关闭失败（驱动异常、USB 转串口被拔出）不该让 Dispose 抛出去，
            // 但必须留痕：以前是空 catch，现场只能看到「设备莫名其妙连不上」。
            RawFrameLogged?.Invoke($"CLOSE_ERR[{PortName}]: {ex.Message}");
        }

        try
        {
            _port.Dispose();
        }
        catch (Exception ex)
        {
            RawFrameLogged?.Invoke($"DISPOSE_ERR[{PortName}]: {ex.Message}");
        }
        _port = null;
    }

    public async Task<byte[]?> SendAndReceiveBytesAsync(
        byte[] request,
        int expectedMinBytes,
        int initialDelayMs = 40,
        int timeoutMs = 600,
        CancellationToken ct = default,
        Func<byte[], int, int>? frameLengthResolver = null)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!_isOpen || _port == null) return null;

            _port.DiscardInBuffer();
            _port.Write(request, 0, request.Length);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {BitConverter.ToString(request)}");

            if (initialDelayMs > 0)
                await Task.Delay(initialDelayMs, ct);

            var deadline = Environment.TickCount64 + timeoutMs;

            byte[] actual = frameLengthResolver == null
                ? await ReadFixedSizeAsync(expectedMinBytes, deadline, ct)
                : await ReadResolvedFrameAsync(expectedMinBytes, frameLengthResolver, deadline, ct);

            RawFrameLogged?.Invoke($"RX[{PortName}]: {BitConverter.ToString(actual)}");
            return actual;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// 原行为：等够 <paramref name="expectedMinBytes"/> 就把缓冲区里现有的字节全部取走。
    /// 设备返回字节数与预期一致时用它，成本最低。
    /// </summary>
    private async Task<byte[]> ReadFixedSizeAsync(int expectedMinBytes, long deadline, CancellationToken ct)
    {
        while (_port!.BytesToRead < expectedMinBytes && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10, ct);
        }

        int available = _port.BytesToRead;
        if (available <= 0) return Array.Empty<byte>();

        var buffer = new byte[available];
        int read = _port.Read(buffer, 0, available);
        return read == available ? buffer : buffer[..read];
    }

    /// <summary>
    /// 两段式读取：
    /// 1) 先只等响应头（3 字节：地址 + 功能码 + 字节数）；
    /// 2) 由解析器按 <c>resp[2]</c> 算出整帧长度；
    /// 3) 继续等余下字节，读满再返回。
    ///
    /// 必要性：毕达斯温湿度模块按「读 5 个寄存器应返回 15 字节、实际返回 17 字节」的
    /// 历史差异存在。只等 15 字节就取走，会把一帧切成「15 字节 + 残留 2 字节」，
    /// 前者 CRC 必失败、后者污染下一次读取；而重试只是重复同样的事。
    /// </summary>
    private async Task<byte[]> ReadResolvedFrameAsync(
        int expectedMinBytes,
        Func<byte[], int, int> frameLengthResolver,
        long deadline,
        CancellationToken ct)
    {
        const int HeaderLength = 3;
        var header = new byte[HeaderLength];
        int headerRead = await ReadExactlyAsync(header, HeaderLength, deadline, ct);

        if (headerRead < HeaderLength)
        {
            // 连响应头都收不全（设备没应答/线路断）：把已收到的交回去，让上层判失败
            return headerRead == 0 ? Array.Empty<byte>() : header[..headerRead];
        }

        int target;
        try
        {
            target = frameLengthResolver(header, headerRead);
        }
        catch
        {
            // 解析器是驱动提供的纯函数，理论上不抛；真抛了也不能把整次读取拖失败
            target = 0;
        }

        if (target <= HeaderLength)
        {
            // 解析器不认这一帧（地址/功能码不符，或数据字节数不足）：
            // 按原样返回已读到的部分，让上层的 CRC/地址校验给出明确失败
            return header;
        }

        var frame = new byte[target];
        header.AsSpan(0, HeaderLength).CopyTo(frame);

        int filled = HeaderLength;
        while (filled < target && Environment.TickCount64 < deadline)
        {
            int available = _port!.BytesToRead;
            if (available <= 0)
            {
                await Task.Delay(5, ct);
                continue;
            }

            int read = _port.Read(frame, filled, Math.Min(available, target - filled));
            if (read <= 0) break;
            filled += read;
        }

        // 超时仍未读满：返回不完整帧（上层 CRC 校验会失败并触发重试），
        // 而不是「假装成功」—— 半帧比空帧更容易造成误判。
        return filled == target ? frame : frame[..filled];
    }

    private async Task<int> ReadExactlyAsync(byte[] buffer, int count, long deadline, CancellationToken ct)
    {
        int read = 0;
        while (read < count && Environment.TickCount64 < deadline)
        {
            int available = _port!.BytesToRead;
            if (available <= 0)
            {
                await Task.Delay(5, ct);
                continue;
            }

            int n = _port.Read(buffer, read, Math.Min(available, count - read));
            if (n <= 0) break;
            read += n;
        }

        return read;
    }

    public async Task<string?> SendAndReadLineAsync(
        string command,
        int timeoutMs = 400,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!_isOpen || _port == null) return null;

            _port.DiscardInBuffer();
            _port.WriteLine(command);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {command}");

            var deadline = Environment.TickCount64 + Math.Max(50, timeoutMs);
            var sb = new System.Text.StringBuilder();
            while (Environment.TickCount64 < deadline)
            {
                if (_port.BytesToRead > 0)
                {
                    sb.Append(_port.ReadExisting());
                    if (sb.ToString().Contains('\n'))
                        break;
                }
                await Task.Delay(15, ct);
            }

            if (_port.BytesToRead > 0)
                sb.Append(_port.ReadExisting());

            var data = sb.ToString();
            if (!string.IsNullOrEmpty(data))
                RawFrameLogged?.Invoke($"RX[{PortName}]: {data.Trim()}");
            return string.IsNullOrEmpty(data) ? null : data;
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<byte[]?> ProbeBytesAsync(byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default)
        => SendAndReceiveBytesAsync(request, minBytes, initialDelayMs: 15, timeoutMs, ct);

    public Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
        => SendAndReadLineAsync(command, timeoutMs, ct);

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        _lock.Dispose();
    }
}
