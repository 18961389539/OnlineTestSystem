using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// PA63000 系列变频电源驱动（RS232，9600, N, 8, 1，默认设备号 0x01）。
/// 自定义 8 字节帧：设备号(1) + 命令码(1) + 操作码(1) + 数据(4, 低字节在前) + 校验码(1, 前 7 字节累加和)。
/// 命令码：'R'(0x52) 读、'W'(0x57) 写（写响应原样回显）、'X'(0x58) 软件复位（无响应）。
/// </summary>
public sealed partial class Pa63000AcPowerSource : IAcPowerSource, IPa63000Communicator
{
    public const byte CommandRead = 0x52;   // 'R'
    public const byte CommandWrite = 0x57;  // 'W'
    public const byte CommandReset = 0x58;  // 'X'

    public const byte OpOutputStatus = 0x30;
    public const byte OpTargetFrequency = 0x31;
    public const byte OpHighRangeVoltage = 0x32;
    public const byte OpAutoRangeVoltage = 0x33;
    public const byte OpMaxCurrent = 0x34;
    public const byte OpOutputOn = 0x35;
    public const byte OpOutputOff = 0x36;
    public const byte OpSerialNumber = 0x4A;
    public const byte OpIrms = 0x60;
    public const byte OpVrms = 0x61;
    public const byte OpIpeak = 0x62;
    public const byte OpVpeak = 0x63;
    public const byte OpPva = 0x64;
    public const byte OpPw = 0x65;
    public const byte OpPf = 0x66;
    public const byte OpFreq = 0x67;

    public const double MinFrequencyHz = 45.0;
    public const double MaxFrequencyHz = 120.0;
    public const double MaxVoltage = 300.0;
    public const double MaxCurrentAmps = 30.0;

    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public Pa63000AcPowerSource(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认 9600,N,8,1。</summary>
    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>设备号 ID（1~28，出厂默认 1）。</summary>
    public byte DeviceId { get; set; } = 0x01;

    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, BaudRate, Parity.None, 8, StopBits, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    /// <summary>读一次输出状态与全部测量量（只读，带一次有界重试）。</summary>
    public Task<AcPowerReading?> ReadAsync(CancellationToken ct = default)
        => SerialRetry.RetryAsync(() => ReadOnceAsync(ct), ct);

    private async Task<AcPowerReading?> ReadOnceAsync(CancellationToken ct)
    {
        if (!IsConnected) return null;

        uint? status = await ReadValueAsync(OpOutputStatus, ct);
        if (status == null) return null;

        uint? vrms = await ReadValueAsync(OpVrms, ct);
        uint? irms = await ReadValueAsync(OpIrms, ct);
        uint? vpeak = await ReadValueAsync(OpVpeak, ct);
        uint? ipeak = await ReadValueAsync(OpIpeak, ct);
        uint? pva = await ReadValueAsync(OpPva, ct);
        uint? pw = await ReadValueAsync(OpPw, ct);
        uint? pf = await ReadValueAsync(OpPf, ct);
        uint? freq = await ReadValueAsync(OpFreq, ct);
        if (vrms == null || irms == null || vpeak == null || ipeak == null
            || pva == null || pw == null || pf == null || freq == null)
            return null;

        return BuildReading(status.Value, vrms.Value, irms.Value, vpeak.Value, ipeak.Value,
            pva.Value, pw.Value, pf.Value, freq.Value);
    }

    public Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default)
        => TryToRaw(hertz, 10, out uint raw) && raw is >= 450 and <= 1200
            ? WriteValueAsync(OpTargetFrequency, raw, ct)
            : Task.FromResult(false);

    /// <summary>自动档目标电压（0x33）：设备按设定值自动切换高低档。</summary>
    public Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default)
        => TryToRaw(volts, 10, out uint raw) && raw <= 3000
            ? WriteValueAsync(OpAutoRangeVoltage, raw, ct)
            : Task.FromResult(false);

    /// <summary>高档目标电压（0x32）：写入后设备切至高档。</summary>
    public Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default)
        => TryToRaw(volts, 10, out uint raw) && raw <= 3000
            ? WriteValueAsync(OpHighRangeVoltage, raw, ct)
            : Task.FromResult(false);

    public Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default)
        => TryToRaw(amps, 1000, out uint raw) && raw <= 30000
            ? WriteValueAsync(OpMaxCurrent, raw, ct)
            : Task.FromResult(false);

    /// <summary>输出开关：写 0x35 允许输出 / 写 0x36 禁止输出（数据位被忽略，手册示例为 0）。</summary>
    public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
        => WriteValueAsync(on ? OpOutputOn : OpOutputOff, 0, ct);

    /// <summary>
    /// 清除故障：写 0x30，数据字节 0=0（清电流过载标志）、1=1（复位清除电源故障报警），
    /// 手册示例 01 57 30 00 01 00 00 89。
    /// </summary>
    public Task<bool> ClearFaultAsync(CancellationToken ct = default)
        => WriteValueAsync(OpOutputStatus, 0x00000100, ct);

    /// <summary>软件复位（'X' 0x58）：手册明确设备不回响应，只保证命令已发出。</summary>
    public async Task<bool> SoftwareResetAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        var request = BuildFrame(DeviceId, CommandReset, 0, 0);
        await _channel.SendAndReceiveBytesAsync(request, 0, 0, 100, ct);
        return true;
    }

    /// <summary>读 4 字节序列号（0x4A，只读）。</summary>
    public async Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default)
        => IsConnected ? await ReadValueAsync(OpSerialNumber, ct) : null;

    // ── 帧收发 ─────────────────────────────────────────────────────────

    private async Task<uint?> ReadValueAsync(byte opcode, CancellationToken ct)
    {
        var request = BuildFrame(DeviceId, CommandRead, opcode, 0);
        var resp = await _channel.SendAndReceiveBytesAsync(request, 8, 20, 400, ct);
        return TryParseResponse(resp, DeviceId, CommandRead, opcode, out uint value) ? value : null;
    }

    private async Task<bool> WriteValueAsync(byte opcode, uint data, CancellationToken ct)
    {
        if (!IsConnected) return false;

        var request = BuildFrame(DeviceId, CommandWrite, opcode, data);
        var resp = await _channel.SendAndReceiveBytesAsync(request, 8, 20, 400, ct);

        // 写响应只保证设备号/命令码/操作码/校验码一致，数据域是操作后的回传值：
        // 输出 ON 请求数据为 0，成功响应回传输出状态 1（01 57 35 01 00 00 00 8E）；
        // 清故障请求 00 01 00 00，成功响应回传清除后的状态。逐字节回显会误判为失败。
        return TryParseResponse(resp, DeviceId, CommandWrite, opcode, out _);
    }

    /// <summary>构造 8 字节帧（手册示例：01 57 33 B0 04 00 00 3F）。</summary>
    public static byte[] BuildFrame(byte deviceId, byte command, byte opcode, uint data)
    {
        var frame = new byte[8];
        frame[0] = deviceId;
        frame[1] = command;
        frame[2] = opcode;
        frame[3] = (byte)(data & 0xFF);
        frame[4] = (byte)((data >> 8) & 0xFF);
        frame[5] = (byte)((data >> 16) & 0xFF);
        frame[6] = (byte)((data >> 24) & 0xFF);
        frame[7] = Checksum(frame.AsSpan(0, 7));
        return frame;
    }

    /// <summary>校验码 = 前 7 字节累加和（取低 8 位）。</summary>
    public static byte Checksum(ReadOnlySpan<byte> firstSeven)
    {
        int sum = 0;
        for (int i = 0; i < 7 && i < firstSeven.Length; i++) sum += firstSeven[i];
        return (byte)(sum & 0xFF);
    }

    /// <summary>校验响应：设备号、命令码、操作码、校验码全部匹配才有效；数据按低字节在前解析。</summary>
    public static bool TryParseResponse(
        byte[]? resp, byte deviceId, byte expectedCommand, byte expectedOpcode, out uint data)
    {
        data = 0;
        if (resp == null || resp.Length < 8) return false;

        var frame = resp.AsSpan(0, 8);
        if (frame[0] != deviceId || frame[1] != expectedCommand || frame[2] != expectedOpcode) return false;
        if (frame[7] != Checksum(frame[..7])) return false;

        data = (uint)(frame[3] | (frame[4] << 8) | (frame[5] << 16) | (frame[6] << 24));
        return true;
    }

    private static AcPowerReading BuildReading(
        uint status, uint vrms, uint irms, uint vpeak, uint ipeak,
        uint pva, uint pw, uint pf, uint freq)
        => new(
            VoltageRms: Math.Round(vrms / 10.0, 1),
            CurrentRms: Math.Round(irms / 1000.0, 3),
            VoltagePeak: Math.Round(vpeak / 10.0, 1),
            CurrentPeak: Math.Round(ipeak / 1000.0, 3),
            ApparentPower: Math.Round(pva / 10.0, 1),
            ActivePower: Math.Round(pw / 10.0, 1),
            PowerFactor: Math.Round(pf / 1000.0, 3),
            Frequency: Math.Round(freq / 10.0, 1),
            // 0x30 状态数据：字节 0 电流过载、字节 1 电源故障、字节 2 高低档、字节 3 是否输出
            IsCurrentOverload: (status & 0xFF) != 0,
            IsPowerFault: ((status >> 8) & 0xFF) != 0,
            IsHighRange: ((status >> 16) & 0xFF) != 0,
            IsOutputOn: ((status >> 24) & 0xFF) != 0);

    private static bool TryToRaw(double value, double scale, out uint raw)
    {
        raw = 0;
        if (!double.IsFinite(value) || value < 0) return false;

        double scaled = Math.Round(value * scale, MidpointRounding.AwayFromZero);
        if (scaled < 0 || scaled > uint.MaxValue) return false;

        raw = (uint)scaled;
        return true;
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
