namespace OnlineTestSystem.Core.Models;

public enum DeviceKind
{
    Io = 0,
    Pressure = 1,
    Electric = 2,
    TempHumi = 3
}

public enum DeviceEventKind
{
    Disconnected = 0,
    Reconnected = 1,
    Error = 2,
    SelfTest = 3
}

/// <summary>设备事件流水：断线、重连、通信错误与自检结果。用于追溯「什么时候掉过线」。</summary>
public class DeviceEvent
{
    public int Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;

    /// <summary>DeviceKind 的名称（Io/Pressure/Electric/TempHumi），存字符串便于直接查库。</summary>
    public string Device { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>界面展示用的设备健康快照，由监控服务周期刷新。</summary>
public sealed record DeviceHealthSnapshot(
    DeviceKind Device,
    string Port,
    bool IsConnected,
    DateTimeOffset? LastFrameAt,
    DateTimeOffset? LastChangedAt,
    int DisconnectCount,
    int ErrorCount,
    string LastError)
{
    public bool HasError => !string.IsNullOrEmpty(LastError);
}

/// <summary>一次重连/自检的结果。</summary>
public sealed record DeviceReconnectResult(DeviceKind Device, bool Success, string Message);
