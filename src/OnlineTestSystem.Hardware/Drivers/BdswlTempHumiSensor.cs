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
    private readonly SerialPortChannel _channel = new();

    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, 9600, Parity.None, 8, StopBits.One, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    public async Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
    {
        var resp = await _channel.SendAndReceiveBytesAsync(ReadCommand, 15, 40, 500, ct);
        return ParseResponse(resp);
    }

    public static EnvironmentReading? ParseResponse(byte[]? resp)
    {
        if (resp == null) return null;

        // 帧长按响应自描述的字节数推导，不再写死 15。
        // VB6 注释自相矛盾：读指令 010300010005 只读 5 个寄存器（15 字节），
        // 注释里却写返回 17 字节。写死 15 会让 17 字节的响应 CRC 必然失败、永久读不到值。
        // 解析需要 resp[3..6] 与 resp[11..12] → 至少 10 个数据字节。
        if (!Crc16Helper.TryGetReadResponseFrameLength(resp, 10, out int frameLen))
            return null;

        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, frameLen)))
            return null;

        double temp = ((resp[3] << 8) + resp[4] - 2000) / 100.0;
        double humi = ((resp[5] << 8) + resp[6]) / 100.0;
        double press = ((resp[11] << 8) + resp[12]) * 10.0 / 1000.0;
        if (press is > 107 or < 99) press = 101.39;

        return new EnvironmentReading(temp, humi, press);
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
