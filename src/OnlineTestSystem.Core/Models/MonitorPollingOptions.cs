namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 待机监控轮询周期的配置快照。
/// <para>
/// 取值都经过 <see cref="Normalized"/> 钳制到验证过的安全范围：
/// 无产品待机 250~500ms；检测到产品带电 100~250ms；断电复位/安全保持只允许 ≤250ms，
/// 不允许为了省 CPU 调慢；环境温湿度 2~5s 且必须小于质量监视器的时间戳过期阈值。
/// </para>
/// <para>
/// 正式测试采样不在这里配置：它由配方/采样调度器（SamplingScheduler）按步骤要求驱动。
/// </para>
/// </summary>
public enum MonitorPollingState
{
    /// <summary>无产品待机：没有上电迹象。</summary>
    Standby,
    /// <summary>空闲但检测到产品带电/等待上电：加快检测。</summary>
    WaitingPowerOn,
    /// <summary>测试完成/中止后等待断电复位：安全相关，不得慢于 250ms。</summary>
    PowerOffReset,
    /// <summary>Unsafe 安全保持：安全相关，不得慢于 250ms。</summary>
    SafetyHold
}

public sealed record MonitorPollingOptions
{
    public static MonitorPollingOptions Default { get; } = new();

    /// <summary>无产品待机时的电表轮询周期（ms），默认 500，范围 250~500。</summary>
    public int StandbyIntervalMs { get; init; } = 500;

    /// <summary>空闲但检测到产品带电/等待上电时的电表轮询周期（ms），默认 200，范围 100~250。</summary>
    public int WaitingPowerOnIntervalMs { get; init; } = 200;

    /// <summary>断电复位等待期间的电表轮询周期（ms），默认 250，只允许 100~250（不得慢于验证基线）。</summary>
    public int PowerOffResetIntervalMs { get; init; } = 250;

    /// <summary>Unsafe 安全保持状态的电表轮询周期（ms），默认 250，只允许 100~250。</summary>
    public int SafetyIntervalMs { get; init; } = 250;

    /// <summary>待机环境温湿度刷新周期（ms），默认 3000，范围 2000~5000。</summary>
    public int EnvironmentRefreshMs { get; init; } = 3000;

    /// <summary>普通状态显示（实时帧最小发布间隔，ms），默认 250，范围 200~500。</summary>
    public int DisplayIntervalMs { get; init; } = 250;

    /// <summary>通信异常首次退避（ms），默认 1000，范围 1000~5000。</summary>
    public int FailureInitialBackoffMs { get; init; } = 1000;

    /// <summary>通信异常退避上限（ms），默认 5000，范围 1000~5000。</summary>
    public int FailureMaxBackoffMs { get; init; } = 5000;

    /// <summary>相同错误日志合并窗口（ms），默认 30000。</summary>
    public int ErrorLogRepeatWindowMs { get; init; } = 30000;

    public MonitorPollingOptions Normalized()
    {
        int standby = ClampOrDefault(StandbyIntervalMs, 250, 500, 500);
        int waitingPower = ClampOrDefault(WaitingPowerOnIntervalMs, 100, 250, 200);
        // 安全相关周期只允许保持或加快，不允许超过已验证的 250ms 基线。
        int powerOff = ClampOrDefault(PowerOffResetIntervalMs, 100, 250, 250);
        int safety = ClampOrDefault(SafetyIntervalMs, 100, 250, 250);
        int env = ClampOrDefault(EnvironmentRefreshMs, 2000, 5000, 3000);
        int display = ClampOrDefault(DisplayIntervalMs, 200, 500, 250);
        int failureInitial = ClampOrDefault(FailureInitialBackoffMs, 1000, 5000, 1000);
        int failureMax = ClampOrDefault(FailureMaxBackoffMs, 1000, 5000, 5000);
        if (failureMax < failureInitial) failureMax = failureInitial;
        int errorWindow = ClampOrDefault(ErrorLogRepeatWindowMs, 1000, 300000, 30000);

        return this with
        {
            StandbyIntervalMs = standby,
            WaitingPowerOnIntervalMs = waitingPower,
            PowerOffResetIntervalMs = powerOff,
            SafetyIntervalMs = safety,
            EnvironmentRefreshMs = env,
            DisplayIntervalMs = display,
            FailureInitialBackoffMs = failureInitial,
            FailureMaxBackoffMs = failureMax,
            ErrorLogRepeatWindowMs = errorWindow
        };
    }

    /// <summary>按运行状态取电表轮询周期（ms）。</summary>
    public int ResolveIntervalMs(MonitorPollingState state) => state switch
    {
        MonitorPollingState.WaitingPowerOn => WaitingPowerOnIntervalMs,
        MonitorPollingState.PowerOffReset => PowerOffResetIntervalMs,
        MonitorPollingState.SafetyHold => SafetyIntervalMs,
        _ => StandbyIntervalMs
    };

    /// <summary>第 <paramref name="consecutiveFailures"/> 次连续失败后的重试间隔：1s→2s→4s→5s 封顶。</summary>
    public int FailureBackoffMs(int consecutiveFailures)
    {
        MonitorPollingOptions options = Normalized();
        if (consecutiveFailures <= 1) return options.FailureInitialBackoffMs;
        long delay = options.FailureInitialBackoffMs;
        int shifts = Math.Min(consecutiveFailures - 1, 10);
        delay = Math.Min((long)options.FailureMaxBackoffMs, delay << shifts);
        return (int)delay;
    }

    /// <summary>
    /// 环境刷新周期的有效值：既要落在配置范围，也必须小于质量监视器的
    /// <paramref name="timestampStaleAfterMs"/> 阈值（留 20% 余量），否则正常刷新会被误判为数据过期。
    /// </summary>
    public int EffectiveEnvironmentRefreshMs(double timestampStaleAfterMs)
    {
        int requested = Normalized().EnvironmentRefreshMs;
        if (!double.IsFinite(timestampStaleAfterMs) || timestampStaleAfterMs <= 0) return requested;
        double ceiling = timestampStaleAfterMs * 0.8;
        if (ceiling <= 250) return 250;
        return (int)Math.Min(requested, ceiling);
    }

    private static int ClampOrDefault(int value, int min, int max, int fallback)
        => value <= 0 ? fallback : Math.Clamp(value, min, max);
}
