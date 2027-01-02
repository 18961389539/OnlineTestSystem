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

/// <summary>质量统计打开历史记录时的来源，供历史页生成可读的下钻说明。</summary>
public enum QualityDrilldownSource
{
    Bucket = 0,
    NgReason = 1,
    Capability = 2,
    Alert = 3,

    /// <summary>SPC 过程监控的异常点：按 RecId 精确打开原始测试记录。</summary>
    Spc = 4
}

/// <summary>
/// 记录能否进入正式过程能力 / 控制图计算的分类。
/// 模拟数据（Mock/Simulation、DEMO-/SIM- 前缀）与设备异常、无效/未完成测量
/// 都必须与正式过程数据分开，不能混入 Cpk 或控制限。
/// </summary>
public enum QualityFormalExclusion
{
    /// <summary>正式过程数据。</summary>
    None = 0,

    /// <summary>模拟/演示数据（Mock 硬件、Simulation 策略、DEMO-/SIM- 前缀）。</summary>
    Simulation = 1,

    /// <summary>设备异常导致测量不可信（TestVerdict=EquipmentError）。</summary>
    EquipmentAnomaly = 2,

    /// <summary>无效或未完成的测量（TestVerdict=Invalid/Incomplete）。</summary>
    InvalidMeasurement = 3
}

/// <summary>
/// 从质量统计带到历史查询的结构化筛选条件。
/// ToExclusive 使用半开区间，支持小时/班次桶和预警窗口的精确下钻。
/// </summary>
public sealed record QualityDrilldownRequest(
    QualityDrilldownSource Source,
    DateTime FromInclusive,
    DateTime ToExclusive,
    string? ModelName = null,
    int? LineNum = null,
    string? Result = null,
    string? ItemKey = null,
    bool ItemMustBeNg = false,
    string? SpecVersionKey = null,
    string? Standard = null,

    /// <summary>精确到单条测试记录（SPC 异常点下钻用）；为空时不过滤。</summary>
    string? RecId = null);

/// <summary>测试记录数据质量检查的共享口径。</summary>
public static class QualityRecordData
{
    public static bool HasTraceableSerialNumber(TestRecord record)
    {
        string sn = (record.Sn ?? string.Empty).Trim();
        if (sn.Length == 0) return false;
        if (string.Equals(sn, "NA", StringComparison.OrdinalIgnoreCase)) return false;
        return !string.Equals(sn, record.RecId, StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasValidSpecSnapshot(TestRecord record)
        => SpecSnapshot.TryParse(record.SpecSnapshotJson) != null;

    /// <summary>
    /// 只有实测或可明确判为有效的环境条件才参与相关性/健康统计。
    /// </summary>
    public static bool HasUsableEnvironment(
        TestRecord record,
        SpecSnapshot? snapshot = null)
    {
        snapshot ??= SpecSnapshot.TryParse(record.SpecSnapshotJson);
        if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.EnvironmentSource)) return false;
        return !IsUnusableEnvironmentValue(snapshot.EnvironmentSource)
               && !IsUnusableEnvironmentValue(snapshot.EnvironmentQuality);
    }

    private static bool IsUnusableEnvironmentValue(string? value)
        => string.Equals(value, "Default", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "Mock", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "Mixed", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "Invalid", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, nameof(EnvironmentDataQuality.Default), StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, nameof(EnvironmentDataQuality.Mock), StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, nameof(EnvironmentDataQuality.Mixed), StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, nameof(EnvironmentDataQuality.Invalid), StringComparison.OrdinalIgnoreCase);

    /// <summary>模拟 / 演示数据使用的 SN 前缀（见 DataGen 与 DemoDataService）。</summary>
    public static readonly string[] SimulationSnPrefixes = { "SIM-", "DEMO-" };

    /// <summary>
    /// 判断一条记录是否属于正式过程数据（过程能力、控制图、趋势预警的输入）。
    /// 口径：
    /// · 模拟：Mock 环境 / Simulation 策略，或 SN 以 SIM-/DEMO- 开头（大小写不敏感）；
    /// · 设备异常：测试终态 EquipmentError；
    /// · 无效测量：测试终态 Invalid / Incomplete。
    /// 老记录（TestVerdict 为空）没有标记时按正式数据兼容处理，避免历史数据整体失效。
    /// </summary>
    public static QualityFormalExclusion ClassifyProcessData(TestRecord record, SpecSnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        snapshot ??= SpecSnapshot.TryParse(record.SpecSnapshotJson);

        string sn = (record.Sn ?? string.Empty).Trim();
        foreach (string prefix in SimulationSnPrefixes)
        {
            if (sn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return QualityFormalExclusion.Simulation;
        }

        if (snapshot != null)
        {
            if (string.Equals(snapshot.EnvironmentPolicy, "Simulation", StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentQuality, nameof(EnvironmentDataQuality.Mock), StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentSource, "Mock", StringComparison.OrdinalIgnoreCase))
                return QualityFormalExclusion.Simulation;
        }

        string verdict = !string.IsNullOrWhiteSpace(record.TestVerdict)
            ? record.TestVerdict
            : snapshot?.TestVerdict ?? string.Empty;

        if (string.Equals(verdict, nameof(TestVerdict.EquipmentError), StringComparison.OrdinalIgnoreCase)
            || string.Equals(record.VerdictReasonCode, TestVerdictReasonCodes.EquipmentError, StringComparison.OrdinalIgnoreCase)
            || string.Equals(snapshot?.TestVerdictReasonCode, TestVerdictReasonCodes.EquipmentError, StringComparison.OrdinalIgnoreCase))
            return QualityFormalExclusion.EquipmentAnomaly;

        if (string.Equals(verdict, nameof(TestVerdict.Invalid), StringComparison.OrdinalIgnoreCase)
            || string.Equals(verdict, nameof(TestVerdict.Incomplete), StringComparison.OrdinalIgnoreCase))
            return QualityFormalExclusion.InvalidMeasurement;

        return QualityFormalExclusion.None;
    }

    /// <summary>是否属于正式过程数据（未命中任何排除条件）。</summary>
    public static bool IsFormalProcessData(TestRecord record)
        => ClassifyProcessData(record) == QualityFormalExclusion.None;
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
    QualityGroupBy GroupBy = QualityGroupBy.Day,
    string? Standard = null)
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
    bool EnoughSamples,
    string Unit = "",
    DateTime? SpecFrom = null,
    string? SpecVersionKey = null)
{
    public bool HasLimits => Lsl.HasValue && Usl.HasValue;

    /// <summary>至少存在一侧规格限（单边规格也能计算 Cpk/Ppk）。</summary>
    public bool HasAnyLimit => Lsl.HasValue || Usl.HasValue;

    public bool HasLowerLimit => Lsl.HasValue;

    public bool HasUpperLimit => Usl.HasValue;

    /// <summary>能力指数计算方法；非正态时为百分位法，此时 Cp/Cpk 留空、Pp/Ppk 为百分位结果。</summary>
    public CapabilityMethod Method { get; init; } = CapabilityMethod.Normal;

    public bool IsNonNormalPercentile => Method == CapabilityMethod.NonNormalPercentile;

    /// <summary>95% 置信区间（仅正态口径、n ≥ 2 时提供；非正态百分位法不提供）。</summary>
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

/// <summary>节拍统计：只统计相邻两台之间的「正常间隔」，超过阈值视为停线单独计。</summary>
public sealed record TaktStats(
    int SampleCount,
    double AverageSeconds,
    double MedianSeconds,
    double P95Seconds,
    int IdleCount,
    double IdleSeconds,
    double UnitsPerHour);

/// <summary>数据质量健康等级。</summary>
public enum QualityDataHealthStatus
{
    NoData = 0,
    Healthy = 1,
    Watch = 2,
    Critical = 3
}

/// <summary>
/// 当前统计区间的数据完整性和分析可信度。综合分取追溯、快照、环境、NG定位四项均值，
/// 能力样本充分度单独用于把状态提升到 Watch，但不因样本少误判数据损坏。
/// </summary>
public sealed record QualityDataHealth(
    int TotalRecords,
    int TraceableRecords,
    int ValidSnapshotRecords,
    int MissingSnapshotRecords,
    int InvalidSnapshotRecords,
    int UsableEnvironmentRecords,
    int NgRecords,
    int LocatedNgRecords,
    int CapabilitySeries,
    int SufficientCapabilitySeries)
{
    public const double HealthyThresholdPercent = 95.0;
    public const double CriticalThresholdPercent = 80.0;

    public static QualityDataHealth Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public bool HasData => TotalRecords > 0;

    public int UntraceableRecords => TotalRecords - TraceableRecords;

    public int UnavailableSnapshotRecords => MissingSnapshotRecords + InvalidSnapshotRecords;

    public int ExcludedEnvironmentRecords => TotalRecords - UsableEnvironmentRecords;

    public int UnlocatedNgRecords => NgRecords - LocatedNgRecords;

    public int InsufficientCapabilitySeries => CapabilitySeries - SufficientCapabilitySeries;

    public double TraceabilityPercent => Percent(TraceableRecords, TotalRecords);

    public double SnapshotPercent => Percent(ValidSnapshotRecords, TotalRecords);

    public double EnvironmentPercent => Percent(UsableEnvironmentRecords, TotalRecords);

    public double NgLocationPercent => NgRecords > 0
        ? Percent(LocatedNgRecords, NgRecords)
        : 100;

    public double CapabilitySamplePercent => CapabilitySeries > 0
        ? Percent(SufficientCapabilitySeries, CapabilitySeries)
        : 0;

    /// <summary>四项数据完整度的等权平均；无 NG 时 NG 定位项按 100% 计算。</summary>
    public double ScorePercent => HasData
        ? Math.Round(
            (TraceabilityPercent + SnapshotPercent + EnvironmentPercent + NgLocationPercent) / 4.0,
            1)
        : 0;

    public QualityDataHealthStatus Status
    {
        get
        {
            if (!HasData) return QualityDataHealthStatus.NoData;

            double worst = Math.Min(
                Math.Min(TraceabilityPercent, SnapshotPercent),
                Math.Min(EnvironmentPercent, NgLocationPercent));
            if (worst < CriticalThresholdPercent)
                return QualityDataHealthStatus.Critical;
            if (worst < HealthyThresholdPercent || InsufficientCapabilitySeries > 0 || CapabilitySeries == 0)
                return QualityDataHealthStatus.Watch;
            return QualityDataHealthStatus.Healthy;
        }
    }

    private static double Percent(int part, int total)
        => total > 0 ? Math.Round(part * 100.0 / total, 1) : 0;
}

/// <summary>
/// 一个完整周期内可用于对比的质量指标。WorstCpk 取该周期各“机型×规格×测量项”
/// 能力行的最低有效 Cpk（缺失时用 Ppk），防止平均值掩盖最弱项。
/// </summary>
public sealed record QualityPeriodMetrics(
    DateTime From,
    DateTime To,
    int Total,
    int Ok,
    int Ng,
    double? WorstCpk,
    double? AverageTaktSeconds,
    int CapabilitySeries)
{
    public bool HasData => Total > 0;

    public double YieldPercent => Total > 0
        ? Math.Round(Ok * 100.0 / Total, 1)
        : 0;

    public double NgRatePercent => Total > 0
        ? Math.Round(Ng * 100.0 / Total, 1)
        : 0;

    public static QualityPeriodMetrics Empty(DateTime from, DateTime to)
        => new(from, to, 0, 0, 0, null, null, 0);
}

/// <summary>当前区间、上一等长区间和去年同期的比较结果。</summary>
public sealed record QualityComparisonSummary(
    QualityPeriodMetrics Current,
    QualityPeriodMetrics Previous,
    QualityPeriodMetrics YearAgo)
{
    public static QualityComparisonSummary Empty { get; } = new(
        QualityPeriodMetrics.Empty(DateTime.MinValue, DateTime.MinValue),
        QualityPeriodMetrics.Empty(DateTime.MinValue, DateTime.MinValue),
        QualityPeriodMetrics.Empty(DateTime.MinValue, DateTime.MinValue));
}

/// <summary>第一层：质量概览（总数 / OK / NG / 良率），页面打开立即返回。</summary>
public sealed record QualityOverview(
    DateTime From,
    DateTime To,
    string? ModelName,
    int? LineNum,
    QualityGroupBy GroupBy,
    string? Standard,
    int ShiftStartHour,
    int ShiftLengthHours,
    int Total,
    int Ok,
    int Ng)
{
    public double YieldPercent => Total > 0 ? Math.Round(Ok * 100.0 / Total, 1) : 0;

    public double NgPercent => Total > 0 ? Math.Round(Ng * 100.0 / Total, 1) : 0;

    public bool HasData => Total > 0;
}

/// <summary>第二层：趋势与分桶（按小时/班次/天/机型分组 + 前后半段良率差）。</summary>
public sealed record QualityTrendData(
    IReadOnlyList<QualityBucket> Buckets,
    double TrendDeltaPoints,
    int Total,
    int Ok,
    int Ng);

/// <summary>第三层：NG 原因 Pareto 与节拍。</summary>
public sealed record QualityNgAnalysis(
    IReadOnlyList<NgReasonItem> NgReasons,
    int NgOccurrences,
    int NgWithoutReason,
    TaktStats Takt);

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

    public QualityDataHealth DataHealth { get; init; } = QualityDataHealth.Empty;

    public QualityComparisonSummary Comparisons { get; init; } = QualityComparisonSummary.Empty;

    /// <summary>本次统计实际筛选的标准代码（CN/EU/US）；null = 全部标准。</summary>
    public string? Standard { get; init; }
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

    // 分步/派生测量项：与 TestReportDataBuilder.BuildMeasuredItems 的 Key 一一对应。
    public const string ItemOpenVacuum = "OpenVacuum";
    public const string ItemOpenP2 = "OpenP2";
    public const string ItemOpenEta = "OpenEta";
    public const string ItemAirWatts = "AirWatts";
    public const string ItemVacPower = "VacPower";
    public const string ItemVacCurrent = "VacCurrent";
    public const string ItemVacQ = "VacQ";
    public const string ItemVacP2 = "VacP2";
    public const string ItemVacEta = "VacEta";

    /// <summary>
    /// 质量统计/SPC 的规范项序，与 TestReportDataBuilder 产出顺序及 TestRecordItemIndex 位序一致。
    /// 具体某条记录有哪些项由记录的规格快照决定，遍历时缺失的项直接跳过。
    /// </summary>
    public static readonly string[] ItemOrder =
    {
        ItemFlow, ItemPower, ItemCurrent, ItemOpenVacuum, ItemOpenP2, ItemOpenEta,
        ItemP2, ItemEfficiency, ItemAirWatts,
        ItemVacuum, ItemVacPower, ItemVacCurrent, ItemVacQ, ItemVacP2, ItemVacEta
    };

    /// <summary>v3 之前固定统计的 6 个旧核心项（快照缺少分步限值时兼容回退用）。</summary>
    public static readonly string[] LegacyCoreItemOrder =
    {
        ItemFlow, ItemPower, ItemCurrent, ItemP2, ItemEfficiency, ItemVacuum
    };
}

/// <summary>过程能力指数的计算方法。</summary>
public enum CapabilityMethod
{
    /// <summary>正态口径：Cp/Cpk 用组内 σ，Pp/Ppk 用整体 σ。</summary>
    Normal = 0,

    /// <summary>非正态（Anderson-Darling p&lt;0.01）：改用 ISO 22514-2 百分位法计算 Pp/Ppk。</summary>
    NonNormalPercentile = 1
}

/// <summary>组内 σ 的估计方式。</summary>
public enum CapabilitySigmaMethod
{
    /// <summary>移动极差法（MRbar / d2，d2 = 1.128），单值流默认口径。</summary>
    MovingRange = 0,

    /// <summary>按连续子组估计（Rbar / d2(n)，尾组不足整组舍去）。</summary>
    Subgroup = 1
}
