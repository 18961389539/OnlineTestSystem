using System.IO.Ports;

namespace OnlineTestSystem.Hardware.Serial;

/// <summary>
/// 实体串口通道。
///
/// 读取路径是事件驱动的：<see cref="SerialPort.DataReceived"/> 触发时把驱动缓冲里的字节收进
/// <see cref="SerialReceiveBuffer"/>，请求线程只负责等待（字节数到齐 / 出现换行 / 到截止时间），
/// 不再用 <c>Task.Delay</c> 轮询 <c>BytesToRead</c>。
///
/// 旧实现每次读都先盲等 <c>initialDelayMs</c>（40~80ms）再按 5~15ms 轮询，而 Windows 定时器
/// 粒度约 15.6ms，单次读比设备实际应答慢 50~150ms；采样循环每 200ms 要读电表 + 真空计，
/// 这部分等待直接压在测试节拍上。
///
/// 并发约束：所有收发经 <see cref="_lock"/> 串行化（一次只发一帧、等一帧），
/// 事件回调只碰 <see cref="SerialReceiveBuffer"/> 的内部锁，不会与请求线程互等。
/// </summary>
public sealed class SerialPortChannel : ISerialChannel, ISerialProbeChannel
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SerialReceiveBuffer _rx = new();

    private volatile SerialPort? _port;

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
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CloseInternal();
            PortName = portName;
            var port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = 1000,
                WriteTimeout = 1000,
                NewLine = "\r\n",
                // 1 字节即触发事件：回调把当前驱动缓冲一次取空，读方按字节数/换行自己判断够不够。
                ReceivedBytesThreshold = 1,
                // VB6 四个 MSComm 全部 DTREnable = -1 'True（frmMain.frm:331/339/347/355、
                // frmDebug.frm:185/248/375/512）。不少 RS232/RS485 转换器靠 DTR 给收发器供电
                // 或做方向控制，.NET 默认 false 会导致换平台后整机通讯不上。
                DtrEnable = true,
                // VB6 未启用 RTS（MSComm 默认 False），保持一致
                RtsEnable = false
            };
            port.DataReceived += OnDataReceived;
            _port = port;
            try
            {
                port.Open();
            }
            catch
            {
                // 打开失败不能把半成品端口留在字段里：摘掉订阅并释放，异常照旧抛给调用方。
                _port = null;
                port.DataReceived -= OnDataReceived;
                port.Dispose();
                throw;
            }
            _isOpen = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task CloseAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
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
        _rx.Clear();

        var port = _port;
        _port = null;
        if (port == null) return;

        try
        {
            port.DataReceived -= OnDataReceived;
        }
        catch
        {
            // 端口对象可能已处于损坏状态，摘订阅失败不影响后面的 Close/Dispose。
        }

        try
        {
            if (port.IsOpen) port.Close();
        }
        catch (Exception ex)
        {
            // 关闭失败（驱动异常、USB 转串口被拔出）不该让 Dispose 抛出去，
            // 但必须留痕：以前是空 catch，现场只能看到「设备莫名其妙连不上」。
            Emit(() => $"CLOSE_ERR[{PortName}]: {ex.Message}");
        }

        try
        {
            port.Dispose();
        }
        catch (Exception ex)
        {
            Emit(() => $"DISPOSE_ERR[{PortName}]: {ex.Message}");
        }
    }

    /// <summary>
    /// DataReceived 回调（线程池线程）：把驱动缓冲里当前可读的字节全部搬进 <see cref="SerialReceiveBuffer"/>。
    /// 只做搬运与唤醒，不做帧解析；帧边界由请求线程按 expectedMinBytes / 帧长解析器判断。
    /// </summary>
    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        if (sender is not SerialPort port || !ReferenceEquals(port, _port)) return;

        try
        {
            int available = port.BytesToRead;
            if (available <= 0) return;

            byte[] chunk = new byte[available];
            int read = port.Read(chunk, 0, available);
            if (read > 0) _rx.Append(chunk.AsSpan(0, read));
        }
        catch (Exception ex)
        {
            // 回调在线程池线程上，异常抛出去会直接终止进程。
            // 关闭/拔线时读到一半失败是正常竞态：留在缓冲里的半截帧由上层超时后判失败，
            // 设备掉线由健康监控触发重连。
            Emit(() => $"RX_ERR[{PortName}]: {ex.Message}");
        }
    }

    public async Task<byte[]?> SendAndReceiveBytesAsync(
        byte[] request,
        int expectedMinBytes,
        int initialDelayMs = 40,
        int timeoutMs = 600,
        CancellationToken ct = default,
        Func<byte[], int, int>? frameLengthResolver = null)
    {
        // initialDelayMs 是旧「先盲等再轮询」实现的预留延时：事件驱动下字节到达会立即唤醒，
        // 盲等只会白等，故忽略。参数保留只为不破坏驱动与测试替身的既有调用签名。
        _ = initialDelayMs;

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var port = _port;
            if (!_isOpen || port == null) return null;

            _rx.Clear();
            port.DiscardInBuffer();
            port.Write(request, 0, request.Length);
            Emit(() => $"TX[{PortName}]: {BitConverter.ToString(request)}");

            long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);

            byte[] actual = frameLengthResolver == null
                ? await ReadFixedSizeAsync(expectedMinBytes, deadline, ct).ConfigureAwait(false)
                : await ReadResolvedFrameAsync(frameLengthResolver, deadline, ct).ConfigureAwait(false);

            Emit(() => $"RX[{PortName}]: {BitConverter.ToString(actual)}");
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
        await _rx.WaitForCountAsync(expectedMinBytes, deadline, ct).ConfigureAwait(false);
        return _rx.TakeAll();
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
        Func<byte[], int, int> frameLengthResolver,
        long deadline,
        CancellationToken ct)
    {
        const int HeaderLength = 3;

        if (!await _rx.WaitForCountAsync(HeaderLength, deadline, ct).ConfigureAwait(false))
        {
            // 连响应头都收不全（设备没应答/线路断）：把已收到的交回去，让上层判失败
            return _rx.TakeAll();
        }

        byte[] header = _rx.Peek(HeaderLength);

        int target;
        try
        {
            target = frameLengthResolver(header, HeaderLength);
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
            return _rx.TakeUpTo(HeaderLength);
        }

        await _rx.WaitForCountAsync(target, deadline, ct).ConfigureAwait(false);

        // 超时仍未读满：返回不完整帧（上层 CRC 校验会失败并触发重试），
        // 而不是「假装成功」—— 半帧比空帧更容易造成误判。
        return _rx.TakeUpTo(target);
    }

    public async Task<string?> SendAndReadLineAsync(
        string command,
        int timeoutMs = 400,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var port = _port;
            if (!_isOpen || port == null) return null;

            _rx.Clear();
            port.DiscardInBuffer();
            port.WriteLine(command);
            Emit(() => $"TX[{PortName}]: {command}");

            long deadline = Environment.TickCount64 + Math.Max(50, timeoutMs);
            await _rx.WaitForNewLineAsync(deadline, ct).ConfigureAwait(false);

            // 到换行或被超时打断后，把已收到的全部取走（与旧实现收尾时再 ReadExisting 一次等价）；
            // 超时只收到半行时同样返回半行，由上层解析判失败。
            byte[] pending = _rx.TakeAll();
            if (pending.Length == 0) return null;

            // 旧实现 ReadExisting 按端口编码（SerialPort 默认 ASCII）解码，这里保持一致。
            string data = port.Encoding.GetString(pending);
            if (data.Length == 0) return null;

            Emit(() => $"RX[{PortName}]: {data.Trim()}");
            return data;
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<byte[]?> ProbeBytesAsync(byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default)
        => SendAndReceiveBytesAsync(request, minBytes, timeoutMs: timeoutMs, ct: ct);

    public Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
        => SendAndReadLineAsync(command, timeoutMs, ct);

    /// <summary>
    /// 推迟帧日志的字符串格式化：没有订阅者时不构造字符串（旧实现每帧都做 BitConverter.ToString
    /// 与插值，纯属给 GC 添负担）；订阅方抛异常也不能打断通讯。
    /// </summary>
    private void Emit(Func<string> messageFactory)
    {
        Action<string>? handler = RawFrameLogged;
        if (handler == null) return;

        try
        {
            handler(messageFactory());
        }
        catch
        {
            // 日志钩子与被测通讯无关，吞掉继续。
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        _lock.Dispose();
    }
}
