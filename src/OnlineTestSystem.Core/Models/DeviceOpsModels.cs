namespace OnlineTestSystem.Core.Models;

public enum DeviceKind
{
    Io = 0,
    Pressure = 1,
    Electric = 2,
    TempHumi = 3,
    PowerSupply = 4,
    AcPowerSource = 5
}

public enum DeviceEventKind
{
    Disconnected = 0,
    Reconnected = 1,
    Error = 2,
    SelfTest = 3,
    NoData = 4
}

/// <summary>设备数据新鲜度：只有测试进行中才能判断“无数据”，空闲时仅标记为 Idle。</summary>
public enum DeviceDataFreshness
{
    Unknown = 0,
    Idle = 1,
    Fresh = 2,
    Warning = 3,
    Stale = 4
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

/// <summary>
/// 数据新鲜度判定：串口打开不代表设备有应答。
/// 测试期间超过 10 秒无帧为 Warning，超过 30 秒为 Stale；空闲时不做“无数据”判断，避免误报。
/// </summary>
public static class DeviceFreshnessEvaluator
{
    public static readonly TimeSpan WarningAfter = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

    public static DeviceDataFreshness Evaluate(
        bool connected,
        bool testing,
        DateTimeOffset? lastFrameAt,
        DateTimeOffset now)
    {
        if (!connected) return DeviceDataFreshness.Unknown;
        if (!testing) return DeviceDataFreshness.Idle;
        if (lastFrameAt is not { } last) return DeviceDataFreshness.Warning;

        TimeSpan age = now - last;
        if (age <= WarningAfter) return DeviceDataFreshness.Fresh;
        if (age <= StaleAfter) return DeviceDataFreshness.Warning;
        return DeviceDataFreshness.Stale;
    }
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
    string LastError,
    DeviceDataFreshness Freshness = DeviceDataFreshness.Unknown)
{
    public bool HasError => !string.IsNullOrEmpty(LastError);
}

/// <summary>一次重连/自检的结果。</summary>
public sealed record DeviceReconnectResult(DeviceKind Device, bool Success, string Message);
