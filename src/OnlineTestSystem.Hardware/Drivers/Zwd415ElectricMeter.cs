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

    public async Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
    {
        var resp = await _channel.SendAndReceiveBytesAsync(ReadCommand, 25, 80, 600, ct);
        return ParseResponse(resp);
    }

    public static ElectricReading? ParseResponse(byte[]? resp)
    {
        if (resp == null) return null;

        // 帧长按响应自描述的字节数推导，不再写死 25。
        // 解析需要偏移 3/7/11/19 的四个 4 字节浮点 → 至少 20 个数据字节。
        if (!Crc16Helper.TryGetReadResponseFrameLength(resp, 20, out int frameLen))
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
