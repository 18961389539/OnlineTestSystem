namespace OnlineTestSystem.Core.Models;

/// <summary>变更对比里除测量项之外的固定变更来源。</summary>
public static class QualityChangeKeys
{
    /// <summary>无法解析快照或快照本身变化（旧记录 ↔ 新记录）。</summary>
    public const string Snapshot = "Snapshot";

    /// <summary>启用的测试步骤发生变化。</summary>
    public const string Steps = "Steps";

    /// <summary>
    /// 步骤执行顺序发生变化。与 <see cref="Steps"/> 分开报：
    /// 启用集合没变、只是先后换了，现场看到的同样是「数值突然平移」，但原因完全不同。
    /// </summary>
    public const string StepOrder = "StepOrder";

    /// <summary>标定档发生变化。</summary>
    public const string Calibration = "CalibrationProfile";

    /// <summary>
    /// 算法口径发生变化：真空聚合口径（max/3 还是 max）或 DC 串联系数。
    /// 这三项不参与判限，但会整体平移测量值——不单独报出来，现场只会看到「数据突然变了」。
    /// </summary>
    public const string Caliber = "AlgorithmCaliber";
}

/// <summary>
/// 一次规格版本变化的前后对比：变化时间前后各取 7 天窗口，
/// 比较良率与变化最明显的测量项均值（按规格带宽折算成百分比）。
/// </summary>
public sealed record ChangeComparisonRow(
    string ModelName,
    DateTime ChangedAt,
    IReadOnlyList<string> ChangedKeys,
    int BeforeCount,
    int AfterCount,
    int BeforeOk,
    int AfterOk,
    string TopItemKey,
    string TopItemUnit,
    double? BeforeItemMean,
    double? AfterItemMean,
    double? ItemDeltaPercentOfWidth)
{
    public double BeforeYieldPercent => Percent(BeforeOk, BeforeCount);

    public double AfterYieldPercent => Percent(AfterOk, AfterCount);

    public double YieldDeltaPoints => Math.Round(AfterYieldPercent - BeforeYieldPercent, 1);

    public bool HasItemDelta => !string.IsNullOrEmpty(TopItemKey);

    private static double Percent(int part, int total)
        => total > 0 ? Math.Round(part * 100.0 / total, 1) : 0;
}

/// <summary>同一台产品上同时超差的测量项组合（缺陷指纹）。</summary>
public sealed record DefectPatternRow(
    IReadOnlyList<string> ItemKeys,
    int Count,
    double PercentOfNg,
    IReadOnlyList<string> Models);

/// <summary>成对超差：两个测量项在同一台产品上同时 NG 的次数。</summary>
public sealed record DefectPairRow(string ItemA, string ItemB, int Count, double PercentOfNg);

/// <summary>设备事件 Pareto 的一行：按设备 + 事件类型聚合。</summary>
public sealed record DeviceEventParetoRow(
    string Device,
    string Kind,
    int Count,
    double Percent,
    double CumulativePercent);

/// <summary>质量专项分析时间线上的事件类型。</summary>
public enum QualityTimelineEntryKind
{
    Production = 0,
    DeviceEvent = 1,
    SpecChange = 2,
    Downtime = 3
}

/// <summary>
/// 质量时间线的一项。事件与每小时生产质量共用同一时间轴；
/// Before/After 仅用于规格变更、设备事件和停机的就近良率影响。
/// </summary>
public sealed record QualityTimelineEntry(
    QualityTimelineEntryKind Kind,
    DateTime At,
    DateTime? Until,
    string ModelName,
    int? LineNum,
    string Device,
    string EventKind,
    string Message,
    int Total,
    int Ok,
    int Ng,
    int BeforeTotal,
    int BeforeOk,
    int AfterTotal,
    int AfterOk,
    IReadOnlyList<string> ChangedKeys)
{
    public double YieldPercent => Total > 0
        ? Math.Round(Ok * 100.0 / Total, 1)
        : 0;

    public double? BeforeYieldPercent => BeforeTotal > 0
        ? Math.Round(BeforeOk * 100.0 / (double)BeforeTotal, 1)
        : null;

    public double? AfterYieldPercent => AfterTotal > 0
        ? Math.Round(AfterOk * 100.0 / (double)AfterTotal, 1)
        : null;

    public double? YieldDeltaPoints =>
        BeforeYieldPercent is { } before && AfterYieldPercent is { } after
            ? Math.Round(after - before, 1)
            : null;
}

/// <summary>区间停机摘要：只统计相邻两台之间超过阈值的正常间隔。</summary>
public sealed record DowntimeSummary(
    int StopCount,
    double TotalMinutes,
    double AverageMinutes,
    double LongestMinutes,
    DateTime? LongestStopStart);

/// <summary>趋势预测的风险等级。</summary>
public enum TrendRiskLevel
{
    Normal = 0,
    Watch = 1,
    High = 2
}

/// <summary>
/// 单个机型 + 测量项的 Cpk / 余量趋势外推。
/// 当前值取最后一个日桶；预测值按日桶线性回归外推 7 天，仅作为趋势参考。
/// </summary>
public sealed record TrendForecastRow(
    string ModelName,
    string ItemKey,
    string Unit,
    int SampleCount,
    int BucketCount,
    double? CurrentCpk,
    double? ForecastCpk,
    double? CpkDeltaPerDay,
    double? CurrentP5MarginPercent,
    double? ForecastP5MarginPercent,
    double? MarginDeltaPerDay,
    TrendRiskLevel Risk);

/// <summary>直方图的一个区间。</summary>
public sealed record DistributionBin(double From, double To, int Count);

/// <summary>
/// 单个机型 + 测量项的测量值分布摘要与直方图。
/// 限值取该组最新一条有快照记录的规格，没有限值时 Lsl/Usl 为 null。
/// </summary>
public sealed record DistributionRow(
    string ModelName,
    string ItemKey,
    string Unit,
    int Count,
    double Mean,
    double StdDev,
    double Min,
    double Max,
    double P5,
    double P95,
    double? Lsl,
    double? Usl,
    int NgCount,
    IReadOnlyList<DistributionBin> Bins)
{
    public bool HasLimits => Lsl.HasValue && Usl.HasValue;
}

/// <summary>专项分析的一次完整结果。</summary>
public sealed record QualityAdvancedSummary(
    DateTime From,
    DateTime To,
    string? ModelName,
    int RecordsAnalyzed,
    IReadOnlyList<ChangeComparisonRow> ChangeComparisons,
    IReadOnlyList<DefectPatternRow> DefectPatterns,
    IReadOnlyList<DefectPairRow> DefectPairs,
    IReadOnlyList<DeviceEventParetoRow> DeviceEventPareto,
    DowntimeSummary Downtime,
    IReadOnlyList<TrendForecastRow> TrendForecasts,
    IReadOnlyList<DistributionRow> Distributions)
{
    public bool HasData => RecordsAnalyzed > 0;

    public bool HasDeviceEvents => DeviceEventPareto.Count > 0;

    public IReadOnlyList<QualityTimelineEntry> Timeline { get; init; } = Array.Empty<QualityTimelineEntry>();

    public bool TimelineTruncated { get; init; }

    public bool HasTimeline => Timeline.Count > 0;

    public static QualityAdvancedSummary Empty(DateTime from, DateTime to, string? modelName, int records, DowntimeSummary downtime)
        => new(
            from,
            to,
            modelName,
            records,
            Array.Empty<ChangeComparisonRow>(),
            Array.Empty<DefectPatternRow>(),
            Array.Empty<DefectPairRow>(),
            Array.Empty<DeviceEventParetoRow>(),
            downtime,
            Array.Empty<TrendForecastRow>(),
            Array.Empty<DistributionRow>());
}
