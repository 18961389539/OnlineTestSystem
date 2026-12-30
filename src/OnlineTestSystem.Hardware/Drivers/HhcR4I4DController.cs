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
    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public HhcR4I4DController(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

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

        // 写应答只代表命令被接受，不能证明继电器实际已释放。
        // 现场这台模块对 FC15 无应答（或回显格式与标准帧不同），
        // 因此发出全关命令后必须用 FC01 读线圈状态做真正的确认。
        var offFrame = Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x0F, 0x00, 0x10, 0x00, 0x04, 0x01, 0x00 });
        await _channel.SendAndReceiveBytesAsync(offFrame, 8, 50, 300, ct);

        var statusFrame = Crc16Helper.HexToBytes("0101001000043C0C");
        var status = await _channel.SendAndReceiveBytesAsync(statusFrame, 6, 50, 600, ct);
        if (status == null || !IsAllOffStatusResponse(status))
            return false;

        return true;
    }

    /// <summary>
    /// 解析 FC01 读线圈响应（01 01 01 00 ... CRC）。只有 0x0010~0x0013 四路都为 0 才算确认关闭。
    /// 公开供协议回归测试直接验证解析规则，不依赖真实串口。
    /// </summary>
    public static bool IsAllOffStatusResponse(ReadOnlySpan<byte> response)
    {
        if (response.Length < 6) return false;

        int byteCount = response[2];
        if (byteCount < 1 || response.Length < 3 + byteCount + 2) return false;
        var frame = response[..(3 + byteCount + 2)];
        if (!Crc16Helper.VerifyModbusCrc(frame)) return false;
        if (frame[0] != 0x01 || frame[1] != 0x01) return false;

        // 模块只使用低 4 位；高位即使非零也不代表这四路输出的状态。
        if ((frame[3] & 0x0F) != 0) return false;
        for (int i = 4; i < 3 + byteCount; i++)
        {
            if (frame[i] != 0) return false;
        }
        return true;
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
