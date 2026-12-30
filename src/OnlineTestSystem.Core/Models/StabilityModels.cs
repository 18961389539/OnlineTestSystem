namespace OnlineTestSystem.Core.Models;

/// <summary>自适应稳定判断使用的一次采样值（V / A / W / kPa / L/s / %）。</summary>
public readonly record struct StabilitySample(
    double Voltage,
    double Current,
    double Power,
    double VacuumKpa,
    double FlowLs,
    double InletEfficiencyPct);

/// <summary>
/// 自适应稳定判断参数。默认值来自初始试验值，具体阈值需结合设备验证调整。
/// 只有配方显式启用并允许的步骤才使用自适应判断，标准规定固定时长的步骤保持原等待。
/// </summary>
public sealed record StabilityOptions
{
    /// <summary>最小等待时间（ms），默认 1s。</summary>
    public int MinWaitMs { get; init; } = 1000;

    /// <summary>最大等待时间（ms），默认 10s。</summary>
    public int MaxWaitMs { get; init; } = 10000;

    /// <summary>滑动窗口样本数，默认 10。</summary>
    public int WindowSize { get; init; } = 10;

    /// <summary>连续稳定窗口数，默认 3。</summary>
    public int StableWindows { get; init; } = 3;

    /// <summary>功率变异系数阈值（%），默认 1%。</summary>
    public double PowerFluctuationPct { get; init; } = 1.0;

    /// <summary>真空度峰峰值/标准差阈值（%），默认 0.5%。</summary>
    public double VacuumFluctuationPct { get; init; } = 0.5;

    /// <summary>稳定判断采样间隔（ms），推荐 100～200ms。</summary>
    public int SamplingIntervalMs { get; init; } = 150;

    /// <summary>电压波动范围/偏差率阈值（%），默认沿用配方电压容差。</summary>
    public double VoltageFluctuationPct { get; init; } = 1.0;

    /// <summary>电流标准差阈值（%）。</summary>
    public double CurrentStdPct { get; init; } = 1.5;

    /// <summary>电流变化斜率阈值（%/样本）。</summary>
    public double CurrentSlopePct { get; init; } = 0.5;

    /// <summary>流量变化斜率阈值（%/样本）。</summary>
    public double FlowSlopePct { get; init; } = 1.0;

    /// <summary>吸入效率连续窗口一致性阈值（%）。</summary>
    public double EfficiencyConsistencyPct { get; init; } = 1.0;

    public static StabilityOptions FromModel(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);

        double power = double.IsFinite(model.AdaptivePowerFluctuationPct) && model.AdaptivePowerFluctuationPct > 0
            ? model.AdaptivePowerFluctuationPct
            : 1.0;
        double vacuum = double.IsFinite(model.AdaptiveVacuumFluctuationPct) && model.AdaptiveVacuumFluctuationPct > 0
            ? model.AdaptiveVacuumFluctuationPct
            : 0.5;
        double voltage = double.IsFinite(model.VoltageTolerancePct) && model.VoltageTolerancePct > 0
            ? model.VoltageTolerancePct
            : 1.0;

        return new StabilityOptions
        {
            MinWaitMs = Math.Max(0, model.AdaptiveMinWaitMs),
            MaxWaitMs = Math.Max(1, model.AdaptiveMaxWaitMs),
            WindowSize = Math.Max(2, model.AdaptiveWindowSize),
            StableWindows = Math.Max(1, model.AdaptiveStableWindows),
            PowerFluctuationPct = power,
            VacuumFluctuationPct = vacuum,
            SamplingIntervalMs = Math.Max(1, model.AdaptiveSamplingIntervalMs),
            VoltageFluctuationPct = voltage,
            CurrentStdPct = Math.Max(1.0, power * 1.5),
            CurrentSlopePct = Math.Max(0.5, power * 0.5),
            FlowSlopePct = Math.Max(1.0, power),
            EfficiencyConsistencyPct = Math.Max(1.0, power)
        };
    }
}

/// <summary>一个滑动窗口内各稳定性指标的实测值。</summary>
public sealed record StabilityMetrics(
    double VoltageRangePct,
    double VoltageDeviationPct,
    double CurrentStdPct,
    double CurrentSlopePct,
    double PowerCvPct,
    double VacuumRangePct,
    double VacuumStdPct,
    double FlowSlopePct,
    double EfficiencyConsistencyPct);

/// <summary>一个滑动窗口的稳定性判定结果。</summary>
public sealed record StabilityEvaluation(
    bool IsStable,
    StabilityMetrics Metrics,
    IReadOnlyList<string> FailedMetrics)
{
    public bool Passed(string metric)
        => !FailedMetrics.Contains(metric, StringComparer.OrdinalIgnoreCase);
}

/// <summary>稳定判断模式/结果标记。</summary>
public static class StabilityModes
{
    /// <summary>固定等待（未启用自适应，或该步骤不在允许范围内）。</summary>
    public const string Fixed = "FixedWait";

    /// <summary>自适应判断在最小/最大等待内达到连续稳定窗口。</summary>
    public const string AdaptiveStable = "AdaptiveStable";

    /// <summary>自适应判断到最大等待仍未稳定（标记不稳定后继续正式采样）。</summary>
    public const string AdaptiveTimeout = "AdaptiveTimeoutUnstable";
}

/// <summary>单个步骤的稳定判断结果，随规格快照冻结。</summary>
public sealed record StepStabilityResult(
    string Step,
    string Mode,
    bool IsStable,
    bool TimedOut,
    int ElapsedMs,
    int SampleCount,
    double? VoltageRangePct = null,
    double? VoltageDeviationPct = null,
    double? CurrentStdPct = null,
    double? CurrentSlopePct = null,
    double? PowerCvPct = null,
    double? VacuumRangePct = null,
    double? VacuumStdPct = null,
    double? FlowSlopePct = null,
    double? EfficiencyConsistencyPct = null);

/// <summary>随测试快照冻结的自适应稳定判断配置。</summary>
public sealed class AdaptiveStabilitySnapshot
{
    public bool Enabled { get; set; }
    public string AllowedSteps { get; set; } = string.Empty;
    public int MinWaitMs { get; set; }
    public int MaxWaitMs { get; set; }
    public int WindowSize { get; set; }
    public int StableWindows { get; set; }
    public double PowerFluctuationPct { get; set; }
    public double VacuumFluctuationPct { get; set; }
    public int SamplingIntervalMs { get; set; }

    public static AdaptiveStabilitySnapshot From(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new AdaptiveStabilitySnapshot
        {
            Enabled = model.AdaptiveStabilityEnabled,
            AllowedSteps = model.AdaptiveStabilitySteps ?? string.Empty,
            MinWaitMs = model.AdaptiveMinWaitMs,
            MaxWaitMs = model.AdaptiveMaxWaitMs,
            WindowSize = model.AdaptiveWindowSize,
            StableWindows = model.AdaptiveStableWindows,
            PowerFluctuationPct = model.AdaptivePowerFluctuationPct,
            VacuumFluctuationPct = model.AdaptiveVacuumFluctuationPct,
            SamplingIntervalMs = model.AdaptiveSamplingIntervalMs
        };
    }
}
