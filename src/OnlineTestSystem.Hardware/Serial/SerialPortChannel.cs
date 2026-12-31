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
/// 并发约束：单个通道的收发经通道自身的 <see cref="_lock"/> 串行化；同一物理串口被多个从站
/// 共用时（如 4I4D 与 ZWD415 同接一条 RS485 总线），所有通道再经物理端口的共享锁串行化
/// 「一次只发一帧、等一帧」，事件回调只碰共享接收缓冲的内部锁，不会与请求线程互等。
///
/// 共享端口按引用计数管理：最后一个通道关闭时才真正 Close/Dispose 物理串口；
/// 同一端口以不同线路参数打开会被拒绝，避免两个从站互相改波特率/停止位。
/// </summary>
public sealed class SerialPortChannel : ISerialChannel, ISerialProbeChannel
{
    private static readonly object PoolGate = new();
    private static readonly Dictionary<string, SharedPort> SharedPorts = new(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private SharedPort? _shared;

    /// <summary>
    /// 打开状态的镜像值。通道附着/脱离共享端口时更新，在锁外直接读不会看到半更新引用。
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
            ReleaseLease();
            string normalized = (portName ?? string.Empty).Trim();
            PortName = normalized;
            SharedPort shared = AcquireSharedPort(normalized, baudRate, parity, dataBits, stopBits);
            shared.Error += OnSharedError;
            _shared = shared;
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
            ReleaseLease();
        }
        finally
        {
            _lock.Release();
        }
    }

    private static SharedPort AcquireSharedPort(
        string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits)
    {
        lock (PoolGate)
        {
            if (SharedPorts.TryGetValue(portName, out SharedPort? existing))
            {
                if (!existing.Matches(baudRate, parity, dataBits, stopBits))
                {
                    throw new InvalidOperationException(
                        $"Serial port '{portName}' is already open with different settings " +
                        $"({existing.Describe()} vs {baudRate},{parity},{dataBits},{stopBits}).");
                }

                existing.RefCount++;
                return existing;
            }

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

            var shared = new SharedPort(portName, port, baudRate, parity, dataBits, stopBits);
            port.DataReceived += shared.OnDataReceived;
            try
            {
                port.Open();
            }
            catch
            {
                // 打开失败不能把半成品端口留在池里：摘掉订阅并释放，异常照旧抛给调用方。
                port.DataReceived -= shared.OnDataReceived;
                port.Dispose();
                throw;
            }

            shared.RefCount = 1;
            SharedPorts[portName] = shared;
            return shared;
        }
    }

    private void ReleaseLease()
    {
        _isOpen = false;
        SharedPort? shared = _shared;
        _shared = null;
        if (shared == null) return;

        shared.Error -= OnSharedError;

        List<string>? errors = null;
        lock (PoolGate)
        {
            shared.RefCount--;
            if (shared.RefCount <= 0)
            {
                if (SharedPorts.TryGetValue(shared.PortName, out SharedPort? current) && ReferenceEquals(current, shared))
                    SharedPorts.Remove(shared.PortName);
                errors = shared.CloseAndDispose();
            }
        }

        if (errors == null) return;
        foreach (string error in errors)
        {
            string message = error;
            Emit(() => message);
        }
    }

    private void OnSharedError(string message) => Emit(() => message);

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
            SharedPort? shared = _shared;
            if (!_isOpen || shared == null) return null;

            await shared.TransactionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                SerialPort port = shared.Port;
                if (!port.IsOpen) return null;

                shared.Rx.Clear();
                port.DiscardInBuffer();
                port.Write(request, 0, request.Length);
                Emit(() => $"TX[{PortName}]: {BitConverter.ToString(request)}");

                long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);

                byte[] actual = frameLengthResolver == null
                    ? await ReadFixedSizeAsync(shared, expectedMinBytes, deadline, ct).ConfigureAwait(false)
                    : await ReadResolvedFrameAsync(shared, frameLengthResolver, deadline, ct).ConfigureAwait(false);

                Emit(() => $"RX[{PortName}]: {BitConverter.ToString(actual)}");
                return actual;
            }
            finally
            {
                shared.TransactionLock.Release();
            }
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
    private static async Task<byte[]> ReadFixedSizeAsync(
        SharedPort shared, int expectedMinBytes, long deadline, CancellationToken ct)
    {
        await shared.Rx.WaitForCountAsync(expectedMinBytes, deadline, ct).ConfigureAwait(false);
        return shared.Rx.TakeAll();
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
    private static async Task<byte[]> ReadResolvedFrameAsync(
        SharedPort shared,
        Func<byte[], int, int> frameLengthResolver,
        long deadline,
        CancellationToken ct)
    {
        const int HeaderLength = 3;

        if (!await shared.Rx.WaitForCountAsync(HeaderLength, deadline, ct).ConfigureAwait(false))
        {
            // 连响应头都收不全（设备没应答/线路断）：把已收到的交回去，让上层判失败
            return shared.Rx.TakeAll();
        }

        byte[] header = shared.Rx.Peek(HeaderLength);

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
            return shared.Rx.TakeUpTo(HeaderLength);
        }

        await shared.Rx.WaitForCountAsync(target, deadline, ct).ConfigureAwait(false);

        // 超时仍未读满：返回不完整帧（上层 CRC 校验会失败并触发重试），
        // 而不是「假装成功」—— 半帧比空帧更容易造成误判。
        return shared.Rx.TakeUpTo(target);
    }

    public async Task<string?> SendAndReadLineAsync(
        string command,
        int timeoutMs = 400,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SharedPort? shared = _shared;
            if (!_isOpen || shared == null) return null;

            await shared.TransactionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                SerialPort port = shared.Port;
                if (!port.IsOpen) return null;

                shared.Rx.Clear();
                port.DiscardInBuffer();
                port.WriteLine(command);
                Emit(() => $"TX[{PortName}]: {command}");

                long deadline = Environment.TickCount64 + Math.Max(50, timeoutMs);
                await shared.Rx.WaitForNewLineAsync(deadline, ct).ConfigureAwait(false);

                // 到换行或被超时打断后，把已收到的全部取走（与旧实现收尾时再 ReadExisting 一次等价）；
                // 超时只收到半行时同样返回半行，由上层解析判失败。
                byte[] pending = shared.Rx.TakeAll();
                if (pending.Length == 0) return null;

                // 旧实现 ReadExisting 按端口编码（SerialPort 默认 ASCII）解码，这里保持一致。
                string data = port.Encoding.GetString(pending);
                if (data.Length == 0) return null;

                Emit(() => $"RX[{PortName}]: {data.Trim()}");
                return data;
            }
            finally
            {
                shared.TransactionLock.Release();
            }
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

    /// <summary>
    /// 一块物理串口及其共享收发资源。RefCount 由 <see cref="PoolGate"/> 保护，
    /// 事务经 <see cref="TransactionLock"/> 串行化，接收事件只写入共享的 <see cref="Rx"/>。
    /// </summary>
    private sealed class SharedPort
    {
        public SharedPort(
            string portName, SerialPort port, int baudRate, Parity parity, int dataBits, StopBits stopBits)
        {
            PortName = portName;
            Port = port;
            BaudRate = baudRate;
            Parity = parity;
            DataBits = dataBits;
            StopBits = stopBits;
        }

        public string PortName { get; }
        public SerialPort Port { get; }
        public int BaudRate { get; }
        public Parity Parity { get; }
        public int DataBits { get; }
        public StopBits StopBits { get; }
        public SemaphoreSlim TransactionLock { get; } = new(1, 1);
        public SerialReceiveBuffer Rx { get; } = new();
        public int RefCount;
        public event Action<string>? Error;

        public bool Matches(int baudRate, Parity parity, int dataBits, StopBits stopBits)
            => BaudRate == baudRate && Parity == parity && DataBits == dataBits && StopBits == stopBits;

        public string Describe() => $"{BaudRate},{Parity},{DataBits},{StopBits}";

        public void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            if (sender is not SerialPort port || !ReferenceEquals(port, Port)) return;

            try
            {
                int available = port.BytesToRead;
                if (available <= 0) return;

                byte[] chunk = new byte[available];
                int read = port.Read(chunk, 0, available);
                if (read > 0) Rx.Append(chunk.AsSpan(0, read));
            }
            catch (Exception ex)
            {
                // 回调在线程池线程上，异常抛出去会直接终止进程。
                // 关闭/拔线时读到一半失败是正常竞态：留在缓冲里的半截帧由上层超时后判失败，
                // 设备掉线由健康监控触发重连。
                Error?.Invoke($"RX_ERR[{PortName}]: {ex.Message}");
            }
        }

        /// <summary>最后一个引用释放后关闭并释放物理串口；返回需要上报的关闭/释放错误。</summary>
        public List<string>? CloseAndDispose()
        {
            List<string>? errors = null;
            try
            {
                Port.DataReceived -= OnDataReceived;
            }
            catch
            {
                // 端口对象可能已处于损坏状态，摘订阅失败不影响后面的 Close/Dispose。
            }

            try
            {
                if (Port.IsOpen) Port.Close();
            }
            catch (Exception ex)
            {
                // 关闭失败（驱动异常、USB 转串口被拔出）不该让 Dispose 抛出去，
                // 但必须留痕：以前是空 catch，现场只能看到「设备莫名其妙连不上」。
                (errors ??= new List<string>()).Add($"CLOSE_ERR[{PortName}]: {ex.Message}");
            }

            try
            {
                Port.Dispose();
            }
            catch (Exception ex)
            {
                (errors ??= new List<string>()).Add($"DISPOSE_ERR[{PortName}]: {ex.Message}");
            }

            TransactionLock.Dispose();
            return errors;
        }
    }
}
