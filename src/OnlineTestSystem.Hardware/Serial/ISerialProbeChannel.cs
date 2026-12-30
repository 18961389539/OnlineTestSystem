using System.IO.Ports;

namespace OnlineTestSystem.Hardware.Serial;

/// <summary>
/// 自动探测用的最小串口通道抽象：只暴露「按参数打开」与「发一帧读应答」，
/// 让 <see cref="Probes.SerialDeviceDetector"/> 可以在不插硬件的情况下用假通道做协议回归测试。
/// </summary>
public interface ISerialProbeChannel : IAsyncDisposable
{
    bool IsOpen { get; }
    Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default);
    Task CloseAsync();

    /// <summary>发二进制帧，等至少 <paramref name="minBytes"/> 字节或超时后返回全部已收字节。</summary>
    Task<byte[]?> ProbeBytesAsync(byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default);

    /// <summary>发 ASCII 行命令，等一行应答。</summary>
    Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default);
}
