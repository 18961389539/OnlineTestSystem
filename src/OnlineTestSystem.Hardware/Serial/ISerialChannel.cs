using System.IO.Ports;

namespace OnlineTestSystem.Hardware.Serial;

/// <summary>
/// 串口通道抽象。协议层（四个驱动）只依赖这个接口，
/// 这样「帧解析、帧长推导、CRC 校验、从站地址校验」都能脱离实体串口做单元测试，
/// 不必为了验证一个 17 字节帧去插硬件。
/// </summary>
public interface ISerialChannel : IAsyncDisposable
{
    bool IsOpen { get; }

    string PortName { get; }

    event Action<string>? RawFrameLogged;

    Task OpenAsync(
        string portName,
        int baudRate,
        Parity parity,
        int dataBits,
        StopBits stopBits,
        CancellationToken ct = default);

    Task CloseAsync();

    /// <summary>发一帧并收回一帧。返回 null 表示无响应或超时。</summary>
    /// <param name="initialDelayMs">
    /// 旧「先盲等再轮询」实现的预留延时。事件驱动实现（<see cref="SerialPortChannel"/>）忽略它：
    /// 收到字节立即唤醒读取方。参数保留只为不破坏驱动与测试替身的既有调用签名。
    /// </param>
    /// <param name="frameLengthResolver">
    /// 两段式读取的帧长解析器：入参是「已收到的响应头」和它的有效长度，
    /// 返回整帧应有长度；返回 0 表示无法识别该帧（回退到只等 expectedMinBytes）。
    ///
    /// 为什么需要它：设备实际返回的字节数可能与请求的寄存器数不一致，
    /// 只按固定字节数等待会把一帧截成两截，CRC 必然失败。
    /// </param>
    Task<byte[]?> SendAndReceiveBytesAsync(
        byte[] request,
        int expectedMinBytes,
        int initialDelayMs = 40,
        int timeoutMs = 600,
        CancellationToken ct = default,
        Func<byte[], int, int>? frameLengthResolver = null);

    /// <summary>发一行命令并读到换行。返回 null 表示无响应。</summary>
    Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default);
}
