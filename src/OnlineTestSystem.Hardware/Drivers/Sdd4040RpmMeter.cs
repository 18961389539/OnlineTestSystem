using System.Diagnostics;
using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 老程序 A2_SDD4040_AD1 转速采集等价驱动（Modbus RTU 脉冲计数器）：
/// 读第 1 路计数寄存器 0x0134：<c>01 03 01 34 00 01 + CRC</c>；
/// 后台约每 2 秒读一次脉冲数，按
/// <c>RPM = 1000 × pulses × 60 / elapsedMs</c> 换算（见 <see cref="RpmCalculator"/>）。
/// </summary>
public sealed class Sdd4040RpmMeter : IRpmMeter
{
    /// <summary>老程序 SDD4040 默认从站地址（ReadOnePulse 固定传 1）。</summary>
    public const byte DefaultSlaveAddress = 1;

    /// <summary>老程序读取第 1 路脉冲（寄存器 0x0134）。</summary>
    public const ushort PulseRegisterChannel1 = 0x0134;

    private readonly ISerialChannel _channel;

    public Sdd4040RpmMeter(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.One;
    public byte SlaveAddress { get; set; } = DefaultSlaveAddress;

    /// <summary>测速窗口（ms），与老程序 bgwReadRPM_Work 的 Delay(2000) 一致；测试可缩短。</summary>
    public int MeasurementWindowMs { get; set; } = RpmCalculator.LegacySampleWindowMs;

    public bool IsConnected => _channel.IsOpen;

    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, BaudRate, Parity.None, 8, StopBits, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    /// <summary>老程序 ReadOnePulse 的等价读取：读取一次第 1 路脉冲计数值（不等待测速窗口）。</summary>
    public Task<int?> ReadPulseCountAsync(CancellationToken ct = default)
    {
        byte slave = SlaveAddress;
        return SerialRetry.RetryAsync(
            async () => ParsePulseResponse(
                await _channel.SendAndReceiveBytesAsync(
                    BuildReadPulseCommand(slave), 7, 50, 600, ct,
                    (header, count) => Crc16Helper.TryPeekReadResponseLength(
                        header.AsSpan(0, count), 2, out int length, expectedSlaveAddress: slave)
                        ? length
                        : 0),
                slave),
            ct);
    }

    /// <summary>
    /// 按老程序后台线程口径测一次转速：先等待测速窗口（默认 2000ms），再读脉冲数并换算 RPM。
    /// </summary>
    public async Task<int?> ReadRpmAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        if (MeasurementWindowMs > 0)
            await Task.Delay(MeasurementWindowMs, ct).ConfigureAwait(false);
        long elapsedMs = Math.Max(1, sw.ElapsedMilliseconds);
        int? pulses = await ReadPulseCountAsync(ct).ConfigureAwait(false);
        return pulses.HasValue ? RpmCalculator.ComputeRpm(pulses.Value, elapsedMs) : null;
    }

    /// <summary>构造 FC03 读 0x0134 一个寄存器的请求帧：{slave} 03 01 34 00 01 + CRC。</summary>
    public static byte[] BuildReadPulseCommand(byte slaveAddress = DefaultSlaveAddress)
        => Crc16Helper.AppendModbusCrc(new byte[] { slaveAddress, 0x03, 0x01, 0x34, 0x00, 0x01 });

    /// <summary>解析 FC03 响应：地址+功能码 03+字节数 02+脉冲高字节/低字节+CRC。</summary>
    public static int? ParsePulseResponse(byte[]? response, byte expectedSlaveAddress = DefaultSlaveAddress)
    {
        if (response == null) return null;
        if (!Crc16Helper.TryGetReadResponseFrameLength(
                response, 2, out int frameLen, expectedSlaveAddress: expectedSlaveAddress))
            return null;
        if (!Crc16Helper.VerifyModbusCrc(response.AsSpan(0, frameLen)))
            return null;
        if (frameLen < 7 || response[2] < 2) return null;
        return (response[3] << 8) | response[4];
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
