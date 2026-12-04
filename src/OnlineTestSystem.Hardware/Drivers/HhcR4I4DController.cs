using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 4 进 4 出 Modbus RTU IO 模块 (HHC-R4I4D)，串口参数 9600, N, 8, 1。
/// </summary>
public sealed class HhcR4I4DController : IIOController
{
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

    public async Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
    {
        if (channel is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(channel), "Channel must be 1..4.");
        if (!IsConnected) return false;

        byte regLo = (byte)(0x10 + (channel - 1));
        byte valHi = on ? (byte)0xFF : (byte)0x00;
        var frame = Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x05, 0x00, regLo, valHi, 0x00 });

        var resp = await _channel.SendAndReceiveBytesAsync(frame, 8, 50, 500, ct);
        if (resp == null || resp.Length < 8) return false;
        return resp.AsSpan(0, 8).SequenceEqual(frame);
    }

    public async Task<bool> SetAllOffAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        var frame = Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x0F, 0x00, 0x10, 0x00, 0x04, 0x01, 0x00 });
        var expected = Crc16Helper.HexToBytes("010F0010000455CD");
        var resp = await _channel.SendAndReceiveBytesAsync(frame, 8, 50, 500, ct);
        if (resp == null || resp.Length < 8) return false;
        return resp.AsSpan(0, 8).SequenceEqual(expected);
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
