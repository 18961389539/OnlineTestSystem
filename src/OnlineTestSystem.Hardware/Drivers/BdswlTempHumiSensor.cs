using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 毕达斯物联温湿度大气压模块驱动，串口参数 9600, N, 8, 1。
/// </summary>
public sealed class BdswlTempHumiSensor : ITempHumiSensor
{
    private static readonly byte[] ReadCommand = Crc16Helper.HexToBytes("010300010005D409");
    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public BdswlTempHumiSensor(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认保持原厂 9600,N,8,1。</summary>
    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.One;

    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    /// <summary>
    /// 打开串口并做一次读应答握手：只有收到合法的温湿度/气压帧才算连接成功。
    /// 串口能打开但没有设备应答时（例如端口被别的转换器占用），必须关闭端口并失败，
    /// 否则 <see cref="IsConnected"/> 会一直为 true，界面误显示“已连接”。
    /// </summary>
    public async Task ConnectAsync(string portName, CancellationToken ct = default)
    {
        await _channel.OpenAsync(portName, BaudRate, Parity.None, 8, StopBits, ct);
        try
        {
            var probe = await ReadAsync(ct);
            if (!probe.HasValue)
                throw new InvalidOperationException("no valid response (handshake failed)");
        }
        catch
        {
            try { await _channel.CloseAsync(); } catch { /* 清理失败不改写原始错误 */ }
            throw;
        }
    }

    public Task DisconnectAsync() => _channel.CloseAsync();

    /// <summary>
    /// 读一次温湿度气压。只读命令，单帧干扰由 <see cref="SerialRetry"/> 兜住。
    ///
    /// 用两段式读取（先等 3 字节读头再按 resp[2] 等余下）而不是写死 15 字节：
    /// 该模块「读 5 个寄存器」的历史文档自相矛盾（15 字节 vs 17 字节），
    /// 按 15 字节硬等会把 17 字节的响应截成「15 + 残留 2」，前者 CRC 必失败、
    /// 后者污染下一次读，重试也只是重复同样的截断。
    /// </summary>
    public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
        => SerialRetry.RetryAsync(
            async () => ParseResponse(await _channel.SendAndReceiveBytesAsync(
                ReadCommand, 15, 40, 500, ct, PeekFrameLength)),
            ct);

    /// <summary>按响应头推算整帧长度：地址 0x01、功能码 0x03、数据字节 ≥10。</summary>
    private static int PeekFrameLength(byte[] header, int count)
        => Crc16Helper.TryPeekReadResponseLength(header.AsSpan(0, count), 10, out int length, expectedSlaveAddress: 0x01)
            ? length
            : 0;

    public static EnvironmentReading? ParseResponse(byte[]? resp)
    {
        if (resp == null) return null;

        // 帧长按响应自描述的字节数推导，不再写死 15。
        // VB6 注释自相矛盾：读指令 010300010005 只读 5 个寄存器（15 字节），
        // 注释里却写返回 17 字节。写死 15 会让 17 字节的响应 CRC 必然失败、永久读不到值。
        // 解析需要 resp[3..6] 与 resp[11..12] → 至少 10 个数据字节。
        if (!Crc16Helper.TryGetReadResponseFrameLength(resp, 10, out int frameLen, expectedSlaveAddress: 0x01))
            return null;

        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, frameLen)))
            return null;

        double temp = ((resp[3] << 8) + resp[4] - 2000) / 100.0;
        double humi = ((resp[5] << 8) + resp[6]) / 100.0;
        double press = ((resp[11] << 8) + resp[12]) * 10.0 / 1000.0;
        return new EnvironmentReading(temp, humi, press, "Sensor", EnvironmentDataQuality.Measured);
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
