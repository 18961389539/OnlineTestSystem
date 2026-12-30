using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 青智单相电参数仪 ZWD415 / 871XC 驱动，串口参数 9600, N, 8, 1。
/// </summary>
public sealed class Zwd415ElectricMeter : IElectricMeter
{
    private static readonly byte[] ReadCommand = Crc16Helper.HexToBytes("01031000000AC10D");
    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public Zwd415ElectricMeter(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认保持原厂 9600,N,8,1。</summary>
    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.One;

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
        => SerialRetry.RetryAsync(
            async () => ParseResponse(await _channel.SendAndReceiveBytesAsync(
                ReadCommand, 25, 80, 600, ct, PeekFrameLength)),
            ct);

    /// <summary>按响应头推算整帧长度：地址 0x01、功能码 0x03、数据字节 ≥20。</summary>
    private static int PeekFrameLength(byte[] header, int count)
        => Crc16Helper.TryPeekReadResponseLength(header.AsSpan(0, count), 20, out int length, expectedSlaveAddress: 0x01)
            ? length
            : 0;

    public static ElectricReading? ParseResponse(byte[]? resp)
    {
        if (resp == null) return null;

        // 帧长按响应自描述的字节数推导，不再写死 25。
        // 解析需要偏移 3/7/11/19 的四个 4 字节浮点 → 至少 20 个数据字节。
        if (!Crc16Helper.TryGetReadResponseFrameLength(resp, 20, out int frameLen, expectedSlaveAddress: 0x01))
            return null;

        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, frameLen)))
            return null;

        float vRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(3, 4));
        float cRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(7, 4));
        float pRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(11, 4));
        float pfRaw = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(19, 4));

        if (!float.IsFinite(vRaw) || !float.IsFinite(cRaw) || !float.IsFinite(pRaw) || !float.IsFinite(pfRaw))
            return null;

        if (MathF.Abs(vRaw) > 1e6f || MathF.Abs(cRaw) > 1e6f || MathF.Abs(pRaw) > 1e7f || MathF.Abs(pfRaw) > 1e6f)
            return null;

        double vol = Math.Round(vRaw, 2);
        double cur = Math.Round(cRaw, 2);
        double pow = Math.Round(pRaw, 2);
        double pf = Math.Round(pfRaw, 0);

        return new ElectricReading(vol, cur, pow, pf);
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
