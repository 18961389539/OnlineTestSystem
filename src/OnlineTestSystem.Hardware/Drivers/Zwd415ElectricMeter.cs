using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 青智单相电参数仪 ZWD415 驱动，串口参数 9600, N, 8, 1。
/// 从站地址可在运行期配置（<see cref="SlaveAddress"/>），默认 2（现场仪表面板地址）。
/// 完整寄存器通信库见 partial 文件 <c>Zwd415ElectricMeter.Library.cs</c>
/// （依据《ZWD414B-ZWD415-ZWD416 寄存器地址 V1.03》）。
/// </summary>
public sealed partial class Zwd415ElectricMeter : IElectricMeter, IZwd415Communicator
{
    /// <summary>默认从站地址：现场 ZWD415 为 2（面板可改，自动探测命中后可覆盖）。</summary>
    public const byte DefaultSlaveAddress = 0x02;

    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public Zwd415ElectricMeter(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认保持原厂 9600,N,8,1。</summary>
    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>从站地址：组帧与应答校验都按它匹配，默认 2。</summary>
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

    /// <summary>
    /// 读一次电参数。只读命令，允许有界重试：单帧 CRC 被打断不该判成产品 NG。
    /// 帧长同样按响应头推导（请求 10 个寄存器 = 20 数据字节，但设备实际返回量不保证）。
    /// </summary>
    public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
    {
        byte slave = SlaveAddress;
        return SerialRetry.RetryAsync(
            async () => ParseResponse(await _channel.SendAndReceiveBytesAsync(
                BuildReadCommand(slave), 25, 80, 600, ct,
                (header, count) => PeekFrameLength(header, count, slave)),
                slave),
            ct);
    }

    /// <summary>构造 FC03 读 0x1000 起 10 个寄存器的请求帧：{从站} 03 10 00 00 0A + CRC。</summary>
    public static byte[] BuildReadCommand(byte slaveAddress)
        => Crc16Helper.AppendModbusCrc(new byte[] { slaveAddress, 0x03, 0x10, 0x00, 0x00, 0x0A });

    /// <summary>按响应头推算整帧长度：从站地址匹配、功能码 0x03、数据字节 ≥20。</summary>
    private static int PeekFrameLength(byte[] header, int count, byte slaveAddress)
        => Crc16Helper.TryPeekReadResponseLength(header.AsSpan(0, count), 20, out int length, expectedSlaveAddress: slaveAddress)
            ? length
            : 0;

    public static ElectricReading? ParseResponse(byte[]? resp, byte expectedSlaveAddress = DefaultSlaveAddress)
    {
        if (resp == null) return null;

        // 帧长按响应自描述的字节数推导，不再写死 25。
        // 基本数据寄存器（0x1000 起）：电压 0x1000、电流 0x1002、有功功率 0x1004、功率因数 0x1006、频率 0x1008；
        // ElectricReading 需要电压/电流/功率/频率，对应帧内偏移 3/7/11/19 的 4 字节大端浮点 → 至少 20 个数据字节。
        if (!Crc16Helper.TryGetReadResponseFrameLength(resp, 20, out int frameLen, expectedSlaveAddress: expectedSlaveAddress))
            return null;

        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, frameLen)))
            return null;

        float vRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(3, 4));
        float cRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(7, 4));
        float pRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(11, 4));
        float freqRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(19, 4));

        if (!float.IsFinite(vRaw) || !float.IsFinite(cRaw) || !float.IsFinite(pRaw) || !float.IsFinite(freqRaw))
            return null;

        if (MathF.Abs(vRaw) > 1e6f || MathF.Abs(cRaw) > 1e6f || MathF.Abs(pRaw) > 1e7f || MathF.Abs(freqRaw) > 1e6f)
            return null;

        // 统一保留 4 位小数：原始浮点在 0.0001 级仍有自然抖动；显示/报表按各自格式取位，
        // 但数据质量冻结检测用该值，取整到 2 位小数会让稳定工频/稳定电流变成连续相同样本，触发 SensorFrozen 误报。
        double vol = Math.Round(vRaw, 4);
        double cur = Math.Round(cRaw, 4);
        double pow = Math.Round(pRaw, 4);
        double freq = Math.Round(freqRaw, 4);

        return new ElectricReading(vol, cur, pow, freq);
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
