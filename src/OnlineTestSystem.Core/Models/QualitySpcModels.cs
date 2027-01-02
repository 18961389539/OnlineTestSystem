namespace OnlineTestSystem.Core.Models;

/// <summary>SPC 控制图种类。数值会出现在导出与界面键里，新增请追加在末尾。</summary>
public enum SpcChartKind
{
    /// <summary>单值图 I（Individual）。</summary>
    Individual = 0,

    /// <summary>移动极差图 MR。</summary>
    MovingRange = 1,

    /// <summary>子组均值图 X̄。</summary>
    Xbar = 2,

    /// <summary>子组极差图 R。</summary>
    Range = 3,

    /// <summary>指数加权移动平均图 EWMA。</summary>
    Ewma = 4,

    /// <summary>累积和图 CUSUM（取 C+ / C- 的较大者绘制）。</summary>
    Cusum = 5
}

/// <summary>SPC 判异规则键；与 <see cref="QualityAlertRules"/> 共用的前三项保持同值。</summary>
public static class SpcRuleKeys
{
    public const string None = "";
    public const string BeyondLimits = QualityAlertRules.BeyondLimits;
    public const string RunShift = QualityAlertRules.RunShift;
    public const string MovingRange = QualityAlertRules.MovingRange;
    public const string RangeOut = "RangeOut";
    public const string Ewma = "Ewma";
    public const string Cusum = "Cusum";
}

/// <summary>样本量 / 判定下限等固定口径。</summary>
public static class SpcThresholds
{
    /// <summary>过程能力推荐样本数（低于此值只作参考并提示）。</summary>
    public const int RecommendedSamples = 30;

    /// <summary>控制图最少样本数；少于该值仍给提示而不是静默给控制限。</summary>
    public const int MinChartSamples = 10;

    /// <summary>正态性检验最少样本数。</summary>
    public const int MinNormalitySamples = 20;

    /// <summary>相关性分析最少成对样本数。</summary>
    public const int MinCorrelationSamples = 20;

    /// <summary>X̄-R 子组大小的默认值。</summary>
    public const int DefaultSubgroupSize = 5;

    /// <summary>X̄-R 至少需要的子组数（低于此值提示样本不足）。</summary>
    public const int MinSubgroups = 4;

    /// <summary>连续同侧判异点数（西方电气规则 2）。</summary>
    public const int RunLength = 7;

    /// <summary>趋势预警：近期窗口默认取最近多少件。</summary>
    public const int DefaultTrendRecentWindow = 50;

    /// <summary>趋势预警：历史稳定批次最少样本数。</summary>
    public const int MinTrendBaselineSamples = 20;

    /// <summary>趋势预警：均值相对变化阈值（百分比）。</summary>
    public const double DefaultTrendWarningPercent = 3.0;

    /// <summary>EWMA 默认平滑系数。</summary>
    public const double DefaultEwmaLambda = 0.2;

    /// <summary>EWMA 默认控制限宽度（L·σ）。</summary>
    public const double DefaultEwmaL = 3.0;

    /// <summary>CUSUM 默认参考值 k（以 σ 为单位）。</summary>
    public const double DefaultCusumK = 0.5;

    /// <summary>CUSUM 默认决策区间 h（以 σ 为单位）。</summary>
    public const double DefaultCusumH = 4.0;

    /// <summary>移动极差法常数 d2(2)。</summary>
    public const double MovingRangeD2 = 1.128;

    /// <summary>移动极差图系数 D4(2)。</summary>
    public const double MovingRangeD4 = 3.267;
}

/// <summary>SPC 可调参数；服务内部会做安全钳制。</summary>
public sealed record SpcOptions(
    int SubgroupSize = SpcThresholds.DefaultSubgroupSize,
    double EwmaLambda = SpcThresholds.DefaultEwmaLambda,
    double EwmaL = SpcThresholds.DefaultEwmaL,
    double CusumK = SpcThresholds.DefaultCusumK,
    double CusumH = SpcThresholds.DefaultCusumH,
    double TrendWarningPercent = SpcThresholds.DefaultTrendWarningPercent,
    int TrendRecentWindow = SpcThresholds.DefaultTrendRecentWindow,
    int MinBaselineSamples = SpcThresholds.MinTrendBaselineSamples,
    CapabilitySigmaMethod SigmaMethod = CapabilitySigmaMethod.MovingRange)
{
    public static SpcOptions Default { get; } = new();
}

/// <summary>控制图上的一个点。RecId 指向产生该点的原始测试记录，供异常下钻。</summary>
public sealed record SpcPlotPoint(
    int Index,
    DateTime Time,
    double Value,
    string RecId,
    bool IsViolation,
    string RuleKey)
{
    /// <summary>子组图（X̄ / R）包含的全部记录号；单值图为空。</summary>
    public IReadOnlyList<string> RecordIds { get; init; } = Array.Empty<string>();
}

/// <summary>一个异常点：哪个图、第几点、对应哪条记录、越了哪条限。</summary>
public sealed record SpcViolation(
    SpcChartKind Chart,
    string ChartKey,
    int Index,
    DateTime Time,
    string RecId,
    double Value,
    double Limit,
    string LimitSide,
    string RuleKey,
    string Detail)
{
    /// <summary>子组图异常涉及的全部记录号（首个为 RecId）。</summary>
    public IReadOnlyList<string> RecordIds { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 一张控制图：中心线、上下控制限（统计控制限，来自过程自身波动）与逐点序列。
/// 与规格限（LSL/USL）无关——两者必须分开解释。
/// </summary>
public sealed record SpcControlSeries(
    SpcChartKind Kind,
    string Key,
    int SampleCount,
    int SubgroupSize,
    double CenterLine,
    double UpperControlLimit,
    double LowerControlLimit,
    bool HasEnoughSamples,
    int MinSamples,
    IReadOnlyList<SpcPlotPoint> Points)
{
    public bool HasPoints => Points.Count > 0;
}

/// <summary>过程能力指标（规格限口径）：Cp/Cpk 用组内 σ，Pp/Ppk 用整体 σ。</summary>
public sealed record SpcCapabilitySummary(
    int Count,
    double Mean,
    double SigmaWithin,
    double SigmaOverall,
    double? Lsl,
    double? Usl,
    double? Cp,
    double? Cpk,
    double? Pp,
    double? Ppk,
    bool HasSpecLimits,
    bool HasEnoughSamples,
    int RecommendedSamples)
{
    public bool HasAnyIndex => Cp.HasValue || Cpk.HasValue || Pp.HasValue || Ppk.HasValue;

    /// <summary>至少有一侧规格限（单边规格也给出 Cpk/Ppk）。</summary>
    public bool HasAnyLimit => Lsl.HasValue || Usl.HasValue;

    public CapabilityMethod Method { get; init; } = CapabilityMethod.Normal;

    public bool IsNonNormalPercentile => Method == CapabilityMethod.NonNormalPercentile;

    /// <summary>95% 置信区间（仅正态口径、n ≥ 2 时提供）。</summary>
    public double? CpLower { get; init; }
    public double? CpUpper { get; init; }
    public double? CpkLower { get; init; }
    public double? CpkUpper { get; init; }
    public double? PpLower { get; init; }
    public double? PpUpper { get; init; }
    public double? PpkLower { get; init; }
    public double? PpkUpper { get; init; }

    /// <summary>非正态百分位指数（ISO 22514-2）；仅当 Anderson-Darling 判定非正态且样本足够时提供。</summary>
    public double? NonNormalPp { get; init; }
    public double? NonNormalPpk { get; init; }
}

/// <summary>正态性检验结论。</summary>
public enum SpcNormalityVerdict
{
    NotEvaluated = 0,
    Normal = 1,
    Suspect = 2,
    NonNormal = 3
}

/// <summary>正态性检验（Anderson-Darling，均值与标准差由样本估计）。</summary>
public sealed record SpcNormalitySummary(
    int SampleCount,
    double Skewness,
    double ExcessKurtosis,
    double AdStatistic,
    double PValue,
    SpcNormalityVerdict Verdict,
    bool HasEnoughSamples,
    int MinSamples);

/// <summary>测量项两两相关性（Pearson r，Fisher z 近似 p 值）。</summary>
public sealed record SpcCorrelationRow(
    string ItemA,
    string ItemB,
    int SampleCount,
    double? PearsonR,
    double? PValue,
    bool HasEnoughSamples,
    int MinSamples);

/// <summary>单个班次（按班次类型聚合）的产质量与各测量项均值。</summary>
public sealed record SpcShiftRow(
    string ShiftKey,
    int Total,
    int Ok,
    int Ng,
    IReadOnlyList<SpcShiftItemStat> Items)
{
    public double YieldPercent => Total > 0 ? Math.Round(Ok * 100.0 / Total, 1) : 0;
}

/// <summary>班次内单个测量项的均值。</summary>
public sealed record SpcShiftItemStat(string ItemKey, int Count, double? Mean);

/// <summary>班次间测量项均值差异；DeltaPercentOfWidth 为差异占规格带宽的百分比。</summary>
public sealed record SpcShiftDelta(
    string ItemKey,
    double? DayMean,
    double? NightMean,
    double? DeltaPercentOfWidth);

/// <summary>班次对比：白班 / 夜班两行 + 逐项差异。</summary>
public sealed record SpcShiftComparison(
    IReadOnlyList<SpcShiftRow> Rows,
    IReadOnlyList<SpcShiftDelta> Deltas,
    int ShiftStartHour,
    int ShiftLengthHours)
{
    public static SpcShiftComparison Empty { get; } = new(
        Array.Empty<SpcShiftRow>(),
        Array.Empty<SpcShiftDelta>(),
        8,
        12);
}

/// <summary>分组内的 NG 原因 Pareto 一项。</summary>
public sealed record SpcParetoRow(
    string Key,
    int Count,
    double Percent,
    double CumulativePercent);

/// <summary>
/// 质量趋势预警：近期均值相对历史稳定批次持续偏移，但仍未越过规格限。
/// 结构化字段供界面本地化拼文案；Message 是语言无关的技术摘要（导出/审计用）。
/// </summary>
public sealed record SpcTrendWarning(
    string ModelName,
    string Standard,
    string SpecVersionKey,
    string VersionLabel,
    string ItemKey,
    string Unit,
    DateTime WindowStart,
    DateTime WindowEndExclusive,
    int RecentCount,
    int BaselineCount,
    int TotalCount,
    double RecentMean,
    double BaselineMean,
    double DeltaPercent,
    double? Lsl,
    double? Usl,
    bool StillInSpec,
    bool IsDecreasing,
    string SuggestedActionKey,
    string Message);

/// <summary>单个「机型 × 测量项」的 SPC 分析结果。</summary>
public sealed record SpcItemAnalysis(
    string ItemKey,
    string Unit,
    int SampleCount,
    double? Lsl,
    double? Usl,
    SpcCapabilitySummary Capability,
    SpcNormalitySummary Normality,
    SpcControlSeries Individual,
    SpcControlSeries MovingRange,
    SpcControlSeries? Xbar,
    SpcControlSeries? Range,
    SpcControlSeries Ewma,
    SpcControlSeries Cusum,
    IReadOnlyList<SpcViolation> Violations)
{
    /// <summary>所有控制图的异常点总数。</summary>
    public int ViolationCount => Violations.Count;
}

/// <summary>一个「机型 × 标准 × 配方版本」统计分组。</summary>
public sealed record SpcGroupAnalysis(
    string GroupKey,
    string ModelName,
    string Standard,
    string SpecVersionKey,
    string VersionLabel,
    DateTime SpecFrom,
    int RecordCount,
    int NgCount,
    IReadOnlyList<SpcItemAnalysis> Items,
    IReadOnlyList<SpcParetoRow> NgReasons,
    SpcShiftComparison Shifts,
    IReadOnlyList<SpcCorrelationRow> Correlations);

/// <summary>本次统计的数据范围与剔除计数（透明展示，便于审计）。</summary>
public sealed record SpcDataScope(
    int TotalRecords,
    int FormalRecords,
    int ExcludedSimulation,
    int ExcludedEquipment,
    int ExcludedInvalid)
{
    public int ExcludedTotal => ExcludedSimulation + ExcludedEquipment + ExcludedInvalid;
}

/// <summary>一次 SPC 过程监控的完整结果。</summary>
public sealed record SpcReport(
    DateTime From,
    DateTime To,
    int? LineNum,
    string? StandardFilter,
    SpcDataScope Scope,
    IReadOnlyList<SpcGroupAnalysis> Groups,
    IReadOnlyList<SpcTrendWarning> TrendWarnings,
    SpcOptions Options)
{
    public bool HasData => Groups.Count > 0;

    public static SpcReport Empty(DateTime from, DateTime to, int? lineNum, string? standard, SpcDataScope scope, SpcOptions options)
        => new(from, to, lineNum, standard, scope, Array.Empty<SpcGroupAnalysis>(), Array.Empty<SpcTrendWarning>(), options);
}
