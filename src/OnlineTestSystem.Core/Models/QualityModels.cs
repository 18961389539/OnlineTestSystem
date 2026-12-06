namespace OnlineTestSystem.Core.Models;

/// <summary>质量统计的分组维度。</summary>
public enum QualityGroupBy
{
    /// <summary>按小时：看当班节拍波动。</summary>
    Hour = 0,

    /// <summary>按班次：默认 08:00 起、每班 12 小时。</summary>
    Shift = 1,

    /// <summary>按自然日。</summary>
    Day = 2,

    /// <summary>按机型：多机型共线时对比良率。</summary>
    Model = 3
}

/// <summary>
/// 一次质量统计查询。区间按「整天」处理：From 当天 00:00 起、To 当天 24:00 止，
/// 与历史查询页的日期语义保持一致（避免 To 默认值把当天数据截断）。
/// </summary>
public sealed record QualityQuery(
    DateTime From,
    DateTime To,
    string? ModelName = null,
    int? LineNum = null,
    QualityGroupBy GroupBy = QualityGroupBy.Day)
{
    public DateTime RangeStart => From.Date;

    public DateTime RangeEndExclusive => To.Date.AddDays(1);

    public static QualityQuery LastDays(int days, QualityGroupBy groupBy = QualityGroupBy.Day)
    {
        var today = DateTime.Today;
        int span = Math.Max(1, days);
        return new QualityQuery(today.AddDays(-(span - 1)), today, null, null, groupBy);
    }
}

/// <summary>一个分组桶的产量与良率。</summary>
public sealed record QualityBucket(
    string Key,
    string Label,
    DateTime Start,
    DateTime End,
    int Total,
    int Ok,
    int Ng)
{
    public double YieldPercent => Total > 0 ? Math.Round(Ok * 100.0 / Total, 1) : 0;

    public double NgPercent => Total > 0 ? Math.Round(Ng * 100.0 / Total, 1) : 0;
}

/// <summary>
/// NG 原因 Pareto 的一项。Key 为测量项键（Q/OpenPower/OpenCurrent/P2/Eta/Vacuum）
/// 或 <see cref="QualityStatisticsKeys.UnknownReason"/>（NG 但无法定位超差项）。
/// Percent 按「超差项出现次数」占比计算，一台机器多项超差会计多次，因此各项之和为 100%。
/// </summary>
public sealed record NgReasonItem(
    string Key,
    int Count,
    double Percent,
    double CumulativePercent);

/// <summary>
/// 单个机型、单个测量项的过程能力。
/// Cpk 用移动极差法估计组内标准差（MRbar/1.128），Ppk 用整体标准差；
/// 单值数据没有子组信息时，这是现场最常用的近似口径。
/// </summary>
public sealed record CapabilityRow(
    string ModelName,
    string ItemKey,
    int Count,
    double Mean,
    double StdDevOverall,
    double SigmaWithin,
    double? Lsl,
    double? Usl,
    double? Cp,
    double? Cpk,
    double? Pp,
    double? Ppk,
    bool LimitsFromSnapshot,
    bool EnoughSamples,
    string Unit = "",
    DateTime? SpecFrom = null)
{
    public bool HasLimits => Lsl.HasValue && Usl.HasValue;
}

/// <summary>节拍统计：只统计相邻两台之间的「正常间隔」，超过阈值视为停线单独计。</summary>
public sealed record TaktStats(
    int SampleCount,
    double AverageSeconds,
    double MedianSeconds,
    double P95Seconds,
    int IdleCount,
    double IdleSeconds,
    double UnitsPerHour);

/// <summary>一次质量统计的完整结果。</summary>
public sealed record QualitySummary(
    DateTime From,
    DateTime To,
    string? ModelName,
    int? LineNum,
    QualityGroupBy GroupBy,
    int Total,
    int Ok,
    int Ng,
    int NgOccurrences,
    int NgWithoutReason,
    double TrendDeltaPoints,
    int ShiftStartHour,
    int ShiftLengthHours,
    IReadOnlyList<QualityBucket> Buckets,
    IReadOnlyList<NgReasonItem> NgReasons,
    IReadOnlyList<CapabilityRow> Capability,
    TaktStats Takt)
{
    public double YieldPercent => Total > 0 ? Math.Round(Ok * 100.0 / Total, 1) : 0;

    public double NgPercent => Total > 0 ? Math.Round(Ng * 100.0 / Total, 1) : 0;

    public bool HasData => Total > 0;
}

/// <summary>统计结果里用到的固定键，避免各处硬编码字符串。</summary>
public static class QualityStatisticsKeys
{
    public const string UnknownReason = "Unknown";

    public const string ItemFlow = "Q";
    public const string ItemPower = "OpenPower";
    public const string ItemCurrent = "OpenCurrent";
    public const string ItemP2 = "P2";
    public const string ItemEfficiency = "Eta";
    public const string ItemVacuum = "Vacuum";

    /// <summary>能力分析的固定项序，与报告行的顺序一致。</summary>
    public static readonly string[] ItemOrder =
    {
        ItemFlow, ItemPower, ItemCurrent, ItemP2, ItemEfficiency, ItemVacuum
    };
}
