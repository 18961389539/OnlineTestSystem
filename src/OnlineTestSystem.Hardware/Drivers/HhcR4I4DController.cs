using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// Modbus RTU IO 模块（协议按《数字量输入输出系列使用手册（RS485/RS232 版）V3.0》）：
/// 默认通讯参数 地址 1、38400, N, 8, 1（S/X 钣金外壳型号默认 9600，自动探测会覆盖）。
/// 线圈寄存器 0x0000 起对应输出 Y1~Y16（四缸机型在 Y9/Y10 接效率2/3气缸）；离散输入寄存器 0x0000 起对应输入 X1~X8。
/// 注意：8 出型号（R4I4D）只有 Y1~Y8 线圈，驱动到 Y9~Y16 需配 16 出模块。
/// </summary>
public sealed class HhcR4I4DController : IIOController
{
    public const byte DefaultSlaveAddress = 0x01;
    public const int DefaultBaudRate = 38400;

    public const int OutputChannelCount = 16;
    public const int InputChannelCount = 8;

    // 线圈寄存器：通道 1 = 0x0000 … 通道 72 = 0x0047（手册 2.2 表 2.1）
    public const ushort CoilStartAddress = 0x0000;
    // 离散输入状态寄存器：通道 1 = 0x0000 … 通道 64 = 0x0040（手册 2.3 表 2.2）
    public const ushort DiscreteInputStartAddress = 0x0000;
    // 输入寄存器：通道 1 = 0x0000 …（手册 2.4 表 2.3）
    public const ushort InputRegisterStartAddress = 0x0000;

    // 保持寄存器（手册 2.5 表 2.4）
    public const ushort RegCommTimeout = 0x0030;
    public const ushort RegInputUpload = 0x0031;
    public const ushort RegSlaveAddress = 0x0032;
    public const ushort RegBaudRate = 0x0033;
    public const ushort RegBatchControl = 0x0034;
    public const ushort RegBitwiseControl = 0x0035;
    public const ushort RegParity = 0x003D;
    public const ushort RegChannelModeStart = 0x0096;

    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public HhcR4I4DController(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认保持手册出厂 38400,N,8,1。</summary>
    public int BaudRate { get; set; } = DefaultBaudRate;
    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>从站地址（手册 1~255，出厂默认 1）；由自动探测结果同步。</summary>
    public byte SlaveAddress { get; set; } = DefaultSlaveAddress;

    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, BaudRate, Parity.None, 8, StopBits, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    // ── 输出控制 ───────────────────────────────────────────────────────

    public async Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
    {
        if (channel is < 1 or > OutputChannelCount)
            throw new ArgumentOutOfRangeException(nameof(channel), "Channel must be 1..16.");
        if (!IsConnected) return false;

        var frame = BuildWriteSingleCoilRequest(SlaveAddress, (ushort)(CoilStartAddress + (channel - 1)), on);
        // 工业现场 RS485 偶发丢一帧响应：写单线圈是幂等的，丢响应时稍等重试一次，避免误报气缸/继电器切换失败。
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            var resp = await _channel.SendAndReceiveBytesAsync(frame, 8, 50, 500, ct);
            if (resp != null && resp.Length >= 8 && resp.AsSpan(0, 8).SequenceEqual(frame))
                return true;
            if (ct.IsCancellationRequested || attempt >= 2)
                return false;
            await Task.Delay(60, ct);
        }
        return false;
    }

    /// <summary>
    /// 批量写多个输出通道：按通道号排序后，把连续通道合并为一段段 FC0F 多线圈帧（段内每个通道都是本次要改的，
    /// 段外的通道一帧都不碰，不需要先读回输出）；孤立的单通道仍走 FC05。
    /// 某段 FC0F 未收到确认（含应答丢失）时对该段逐路 FC05 幂等重写兜底；任一段最终失败返回 false。
    /// </summary>
    public async Task<bool> SetChannelsAsync(
        IReadOnlyList<(int Channel, bool On)> changes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0) return true;
        if (!IsConnected) return false;
        foreach (var (channel, _) in changes)
        {
            if (channel is < 1 or > OutputChannelCount)
                throw new ArgumentOutOfRangeException(nameof(changes), "Channel must be 1..16.");
        }

        // 同一通道重复给出时以最后一次为准，并按通道号排序便于合并连续区间。
        var desired = new SortedDictionary<int, bool>();
        foreach (var (channel, on) in changes)
            desired[channel] = on;
        var items = desired.ToArray();

        bool allOk = true;
        int index = 0;
        while (index < items.Length)
        {
            int end = index;
            while (end + 1 < items.Length && items[end + 1].Key == items[end].Key + 1)
                end++;
            int runCount = items[end].Key - items[index].Key + 1;

            bool runOk;
            if (runCount == 1)
            {
                runOk = await SetChannelAsync(items[index].Key, items[index].Value, ct).ConfigureAwait(false);
            }
            else
            {
                runOk = await WriteCoilRunAsync(items, index, end, ct).ConfigureAwait(false);
                if (!runOk)
                {
                    // FC0F 未确认（含应答丢失但设备可能已执行）：该段逐路幂等重写，避免半写状态。
                    runOk = true;
                    for (int i = index; i <= end; i++)
                    {
                        if (!await SetChannelAsync(items[i].Key, items[i].Value, ct).ConfigureAwait(false))
                            runOk = false;
                    }
                }
            }
            if (!runOk) allOk = false;
            index = end + 1;
        }
        return allOk;
    }

    private async Task<bool> WriteCoilRunAsync(
        KeyValuePair<int, bool>[] items, int from, int to, CancellationToken ct)
    {
        int minChannel = items[from].Key;
        int count = items[to].Key - minChannel + 1;
        int byteCount = (count + 7) / 8;
        var data = new byte[byteCount];
        for (int i = from; i <= to; i++)
        {
            if (!items[i].Value) continue;
            int bit = items[i].Key - minChannel;
            data[bit / 8] |= (byte)(1 << (bit % 8));
        }

        ushort startAddress = (ushort)(CoilStartAddress + (minChannel - 1));
        var frame = BuildWriteMultipleCoilsRequest(SlaveAddress, startAddress, count, data);
        var expectedEcho = Crc16Helper.AppendModbusCrc(new byte[]
        {
            SlaveAddress, 0x0F,
            (byte)(startAddress >> 8), (byte)(startAddress & 0xFF),
            (byte)(count >> 8), (byte)(count & 0xFF)
        });

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            var resp = await _channel.SendAndReceiveBytesAsync(frame, 8, 50, 500, ct).ConfigureAwait(false);
            if (resp != null && resp.Length >= 8 && resp.AsSpan(0, 8).SequenceEqual(expectedEcho))
                return true;
            if (ct.IsCancellationRequested || attempt >= 2)
                return false;
            await Task.Delay(60, ct).ConfigureAwait(false);
        }
        return false;
    }

    public Task<bool> SetAllOffAsync(CancellationToken ct = default) => SetAllAsync(false, ct);

    public async Task<bool> SetAllAsync(bool on, CancellationToken ct = default)
    {
        if (!IsConnected) return false;

        // FC0F 写 16 路线圈（Y1~Y16）：全开数据字节 0xFF 0xFF，全关 0x00 0x00
        byte fill = on ? (byte)0xFF : (byte)0x00;
        var frame = BuildWriteMultipleCoilsRequest(
            SlaveAddress, CoilStartAddress, OutputChannelCount, new[] { fill, fill });

        var expectedEcho = Crc16Helper.AppendModbusCrc(new byte[]
        {
            SlaveAddress, 0x0F,
            (byte)(CoilStartAddress >> 8), (byte)(CoilStartAddress & 0xFF),
            0x00, OutputChannelCount
        });

        // 同 SetChannelAsync：RS485 偶发丢响应时重试一次，全开/全关命令本身幂等。
        bool echoOk = false;
        for (int attempt = 1; attempt <= 2 && !echoOk; attempt++)
        {
            var resp = await _channel.SendAndReceiveBytesAsync(frame, 8, 50, 500, ct);
            echoOk = resp != null && resp.Length >= 8 && resp.AsSpan(0, 8).SequenceEqual(expectedEcho);
            if (!echoOk && attempt < 2 && !ct.IsCancellationRequested)
                await Task.Delay(60, ct);
        }
        if (!echoOk) return false;

        // 写应答只代表命令被接受，再用 FC01 读线圈状态做真正的确认（读状态同样允许一次重试）。
        int expectedMask = on ? 0xFFFF : 0x0000;
        bool confirmed = false;
        for (int attempt = 1; attempt <= 2 && !confirmed; attempt++)
        {
            var status = await _channel.SendAndReceiveBytesAsync(
                BuildReadCoilsRequest(SlaveAddress, CoilStartAddress, OutputChannelCount), 6, 50, 600, ct);
            confirmed = status != null
                        && TryParseBitsResponse(status, SlaveAddress, 0x01, OutputChannelCount, out int mask)
                        && mask == expectedMask;
            if (!confirmed && attempt < 2 && !ct.IsCancellationRequested)
                await Task.Delay(60, ct);
        }

        return confirmed;
    }

    public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default)
    {
        // 保持寄存器 0x0035：最低位通道 1，最高位通道 16（Y1~Y16）
        if (bitmask is < 0 or > 0xFFFF) return Task.FromResult(false);
        return WriteHoldingRegisterAsync(RegBitwiseControl, (ushort)bitmask, ct);
    }

    // ── 状态读取 ───────────────────────────────────────────────────────

    /// <summary>读 16 路线圈（输出 Y1~Y16）实际状态（FC01，线圈寄存器 0x0000 起）。</summary>
    public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default)
        => SerialRetry.RetryAsync(() => ReadBitsAsync(0x01, CoilStartAddress, OutputChannelCount, ct), ct);

    /// <summary>读 8 路离散输入（X1~X8）实际状态（FC02，离散输入寄存器 0x0000 起）。</summary>
    public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default)
        => SerialRetry.RetryAsync(() => ReadBitsAsync(0x02, DiscreteInputStartAddress, InputChannelCount, ct), ct);

    private async Task<bool[]?> ReadBitsAsync(byte functionCode, ushort address, int count, CancellationToken ct)
    {
        if (!IsConnected) return null;

        var request = functionCode == 0x01
            ? BuildReadCoilsRequest(SlaveAddress, address, (ushort)count)
            : BuildReadDiscreteInputsRequest(SlaveAddress, address, (ushort)count);
        int expectedMin = 3 + (count + 7) / 8 + 2;
        var resp = await _channel.SendAndReceiveBytesAsync(request, expectedMin, 50, 500, ct);
        if (resp == null || !TryParseBitsResponse(resp, SlaveAddress, functionCode, count, out int mask))
            return null;

        var result = new bool[count];
        for (int i = 0; i < count; i++) result[i] = ((mask >> i) & 1) != 0;
        return result;
    }

    /// <summary>FC03 读保持寄存器（用于通道工作模式等参数寄存器）。</summary>
    public Task<ushort[]?> ReadHoldingRegistersAsync(ushort address, ushort count, CancellationToken ct = default)
        => SerialRetry.RetryAsync(() => ReadRegistersOnceAsync(0x03, address, count, ct), ct);

    /// <summary>FC04 读输入寄存器（手册 2.4：通道输入状态 / 按位状态 0x0032~0x0034）。</summary>
    public Task<ushort[]?> ReadInputRegistersAsync(ushort address, ushort count, CancellationToken ct = default)
        => SerialRetry.RetryAsync(() => ReadRegistersOnceAsync(0x04, address, count, ct), ct);

    private async Task<ushort[]?> ReadRegistersOnceAsync(
        byte functionCode, ushort address, ushort count, CancellationToken ct)
    {
        if (!IsConnected || count == 0) return null;

        var request = BuildReadRegistersRequest(SlaveAddress, functionCode, address, count);
        int expectedMin = 3 + count * 2 + 2;
        var resp = await _channel.SendAndReceiveBytesAsync(request, expectedMin, 50, 500, ct);
        return resp != null && TryParseRegistersResponse(resp, SlaveAddress, functionCode, count, out var registers)
            ? registers
            : null;
    }

    // ── 通道工作模式 ───────────────────────────────────────────────────

    public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default)
    {
        if (channel is < 1 or > OutputChannelCount)
            throw new ArgumentOutOfRangeException(nameof(channel), "Channel must be 1..16.");
        if (!Enum.IsDefined(mode)) return Task.FromResult(false);

        // 手册：设置第一通道为联动模式 → 01 06 00 96 00 01 A8 26
        return WriteHoldingRegisterAsync((ushort)(RegChannelModeStart + (channel - 1)), (ushort)mode, ct);
    }

    public async Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default)
    {
        if (channel is < 1 or > OutputChannelCount)
            throw new ArgumentOutOfRangeException(nameof(channel), "Channel must be 1..16.");

        var registers = await ReadHoldingRegistersAsync((ushort)(RegChannelModeStart + (channel - 1)), 1, ct);
        if (registers == null || registers.Length < 1) return null;
        return registers[0] <= (ushort)IoChannelMode.AutoReset ? (IoChannelMode)registers[0] : null;
    }

    // ── 模块参数（保持寄存器）──────────────────────────────────────────

    /// <summary>通讯超时检测：N×0.1s，0 关闭（手册示例 10 秒 → 01 06 00 30 00 64 88 2E）。</summary>
    public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return Task.FromResult(false);

        double raw = Math.Round(seconds * 10, MidpointRounding.AwayFromZero);
        if (raw > ushort.MaxValue) return Task.FromResult(false);
        return WriteHoldingRegisterAsync(RegCommTimeout, (ushort)raw, ct);
    }

    /// <summary>
    /// 输入口状态主动上传：0 不主动上传（默认），1 输入变化时上传，&gt;1 间隔 (N-1)×0.01s。
    /// 手册示例：变化上传 01 06 00 31 00 01 19 C5；每 1 秒 01 06 00 31 00 64 D9 EE。
    /// </summary>
    public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default)
    {
        if (mode is < 0 or > ushort.MaxValue) return Task.FromResult(false);
        return WriteHoldingRegisterAsync(RegInputUpload, (ushort)mode, ct);
    }

    /// <summary>
    /// FC06 写单个保持寄存器：用于站号(0x0032)、波特率(0x0033)、校验(0x003D)等参数寄存器；
    /// 修改站号/波特率/校验后需按手册重新上电生效。
    /// </summary>
    public async Task<bool> WriteHoldingRegisterAsync(ushort address, ushort value, CancellationToken ct = default)
    {
        if (!IsConnected) return false;

        var frame = BuildWriteSingleRegisterRequest(SlaveAddress, address, value);
        // 同单线圈写入：RS485 偶发丢响应时重试一次，FC06 写单寄存器本身幂等。
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            var resp = await _channel.SendAndReceiveBytesAsync(frame, 8, 50, 500, ct);
            if (resp != null && resp.Length >= 8 && resp.AsSpan(0, 8).SequenceEqual(frame))
                return true;
            if (ct.IsCancellationRequested || attempt >= 2)
                return false;
            await Task.Delay(60, ct);
        }
        return false;
    }

    // ── 帧构造（对照手册范例）──────────────────────────────────────────

    /// <summary>FC01 读线圈（手册示例读通道 1：01 02 00 00 00 01 B9 CA 为 FC02，FC01 同结构仅功能码不同）。</summary>
    public static byte[] BuildReadCoilsRequest(byte slave, ushort address, ushort count)
        => BuildReadRegistersRequest(slave, 0x01, address, count);

    /// <summary>FC02 读离散输入（手册示例：01 02 00 00 00 01 B9 CA）。</summary>
    public static byte[] BuildReadDiscreteInputsRequest(byte slave, ushort address, ushort count)
        => BuildReadRegistersRequest(slave, 0x02, address, count);

    /// <summary>FC03 读保持寄存器 / FC04 读输入寄存器。</summary>
    public static byte[] BuildReadRegistersRequest(byte slave, byte functionCode, ushort address, ushort count)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            functionCode,
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            (byte)(count >> 8),
            (byte)(count & 0xFF)
        });

    /// <summary>FC05 写单个线圈（手册示例开：01 05 00 00 FF 00 8C 3A；关：01 05 00 00 00 00 CD CA）。</summary>
    public static byte[] BuildWriteSingleCoilRequest(byte slave, ushort address, bool on)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            0x05,
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            (byte)(on ? 0xFF : 0x00),
            0x00
        });

    /// <summary>FC06 写单个保持寄存器（手册示例：01 06 00 96 00 01 A8 26）。</summary>
    public static byte[] BuildWriteSingleRegisterRequest(byte slave, ushort address, ushort value)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            0x06,
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            (byte)(value >> 8),
            (byte)(value & 0xFF)
        });

    /// <summary>FC0F 写多个线圈（手册示例：01 0F 00 00 00 04 01 0F 7E 92）。</summary>
    public static byte[] BuildWriteMultipleCoilsRequest(byte slave, ushort address, int count, byte[] data)
    {
        if (count is < 1 or > 1968)
            throw new ArgumentOutOfRangeException(nameof(count), "Coil count must be 1..1968.");

        int byteCount = (count + 7) / 8;
        if (data.Length < byteCount)
            throw new ArgumentException("Data length is insufficient for the coil count.", nameof(data));

        var payload = new byte[7 + byteCount];
        payload[0] = slave;
        payload[1] = 0x0F;
        payload[2] = (byte)(address >> 8);
        payload[3] = (byte)(address & 0xFF);
        payload[4] = (byte)(count >> 8);
        payload[5] = (byte)(count & 0xFF);
        payload[6] = (byte)byteCount;
        Array.Copy(data, 0, payload, 7, byteCount);
        return Crc16Helper.AppendModbusCrc(payload);
    }

    // ── 响应解析 ───────────────────────────────────────────────────────

    /// <summary>
    /// 解析 FC01/FC02 位响应（01 01 01 00 51 88 / 01 02 01 00 A1 88）：
    /// 低位在前按通道顺序还原为位掩码，只取前 count 位。
    /// </summary>
    public static bool TryParseBitsResponse(
        ReadOnlySpan<byte> resp, byte slave, byte functionCode, int count, out int bitmask)
    {
        bitmask = 0;
        if (count is < 1 or > 64) return false;

        int minDataBytes = (count + 7) / 8;
        if (!Crc16Helper.TryGetReadResponseFrameLength(
                resp, minDataBytes, out int frameLen, expectedSlaveAddress: slave, functionCode: functionCode))
            return false;
        if (!Crc16Helper.VerifyModbusCrc(resp[..frameLen])) return false;

        int byteCount = resp[2];
        int value = 0;
        for (int i = 0; i < byteCount && i < 4; i++)
            value |= resp[3 + i] << (8 * i);

        int mask = count >= 32 ? unchecked((int)0xFFFFFFFF) : (1 << count) - 1;
        bitmask = value & mask;
        return true;
    }

    /// <summary>解析 FC03/FC04 寄存器响应（01 04 02 00 01 78 F0 → 1 个寄存器 0x0001）。</summary>
    public static bool TryParseRegistersResponse(
        ReadOnlySpan<byte> resp, byte slave, byte functionCode, int count, out ushort[] registers)
    {
        registers = Array.Empty<ushort>();
        if (count < 1) return false;

        if (!Crc16Helper.TryGetReadResponseFrameLength(
                resp, count * 2, out int frameLen, expectedSlaveAddress: slave, functionCode: functionCode))
            return false;
        if (!Crc16Helper.VerifyModbusCrc(resp[..frameLen])) return false;

        var result = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            int offset = 3 + i * 2;
            result[i] = (ushort)((resp[offset] << 8) | resp[offset + 1]);
        }
        registers = result;
        return true;
    }

    /// <summary>
    /// 解析 FC01 读线圈响应（01 01 02 00 00 ... CRC）。只有 Y1~Y16 十六路都为 0 才算确认关闭。
    /// 公开供协议回归测试直接验证解析规则，不依赖真实串口。
    /// </summary>
    public static bool IsAllOffStatusResponse(ReadOnlySpan<byte> response)
        => TryParseBitsResponse(response, DefaultSlaveAddress, 0x01, OutputChannelCount, out int mask) && mask == 0;

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
