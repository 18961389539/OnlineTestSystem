namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 一次通过率与复测统计。只统计能按 SN 归并的记录；
/// 未启用条码时 SN 等于 RecId，无法区分同一台产品的多次测试。
/// </summary>
public sealed record FirstPassStats(
    int Units,
    int FirstPassOk,
    int FinalOk,
    int RetestedUnits,
    int ExtraRecords,
    int Recovered,
    double FpyPercent,
    double FinalYieldPercent,
    double RecoveryPercent,
    bool BarcodeTraceable,
    int UntraceableRecords)
{
    public bool HasData => Units > 0;
}

/// <summary>复测链中的一台产品：首测与末测结果、测试次数。</summary>
public sealed record RetestRow(
    string Sn,
    int TestCount,
    string FirstResult,
    string FinalResult,
    DateTime FirstTime,
    DateTime LastTime);

/// <summary>
/// 测量项与环境条件的 Pearson 相关系数。
/// 样本不足 12 条时 r 为 null；环境值为默认值的记录不参与计算。
/// </summary>
public sealed record EnvironmentCorrelationRow(
    string ModelName,
    string ItemKey,
    string Unit,
    int SampleCount,
    double? TemperatureR,
    double? HumidityR,
    double? PressureR)
{
    public bool HasEnoughSamples => SampleCount >= 12;

    public bool HasAnyStrongCorrelation =>
        (TemperatureR is double t && Math.Abs(t) >= 0.5) ||
        (HumidityR is double h && Math.Abs(h) >= 0.5) ||
        (PressureR is double p && Math.Abs(p) >= 0.5);
}

/// <summary>
/// 标定档对比。只在同一机型内比较；没有规格快照的记录归入
/// <see cref="QualityInsightKeys.UnknownProfile"/>，不参与标定结论。
/// </summary>
public sealed record CalibrationComparisonRow(
    string ModelName,
    string ProfileKey,
    int Count,
    int Ok,
    int Ng,
    bool FromSnapshot,
    double? MeanQ,
    string QUnit,
    double? MeanP2,
    string P2Unit,
    double? MeanEta,
    string EtaUnit,
    double? MeanVacuum,
    string VacuumUnit)
{
    public double YieldPercent => Count > 0 ? Math.Round(Ok * 100.0 / Count, 1) : 0;
}

/// <summary>
/// 单个机型、单个测量项的性能余量。
/// 余量 = min(值-下限, 上限-值) ÷ (上限-下限) × 100%，低于 10% 记为临界。
/// </summary>
public sealed record MarginRow(
    string ModelName,
    string ItemKey,
    string Unit,
    int Count,
    double MeanMarginPercent,
    double P5MarginPercent,
    int CriticalCount,
    int MissingSnapshotCount)
{
    public double CriticalRatePercent => Count > 0
        ? Math.Round(CriticalCount * 100.0 / Count, 1)
        : 0;

    /// <summary>组内存在无快照记录，限值回退到了当前机型设置。</summary>
    public bool HasCurrentLimitFallback => MissingSnapshotCount > 0;

    public bool IsCritical => CriticalCount > 0;
}

/// <summary>深入分析的一次完整结果。</summary>
public sealed record QualityInsightSummary(
    DateTime From,
    DateTime To,
    string? ModelName,
    int RecordsAnalyzed,
    int MissingSnapshotRecords,
    int EnvironmentExcludedRecords,
    bool TooManyRecords,
    FirstPassStats FirstPass,
    IReadOnlyList<RetestRow> Retests,
    IReadOnlyList<EnvironmentCorrelationRow> Environment,
    IReadOnlyList<CalibrationComparisonRow> Calibrations,
    IReadOnlyList<MarginRow> Margins)
{
    public bool HasData => RecordsAnalyzed > 0;

    public static QualityInsightSummary Empty(DateTime from, DateTime to, string? modelName) => new(
        from,
        to,
        modelName,
        0,
        0,
        0,
        false,
        new FirstPassStats(0, 0, 0, 0, 0, 0, 0, 0, 0, false, 0),
        Array.Empty<RetestRow>(),
        Array.Empty<EnvironmentCorrelationRow>(),
        Array.Empty<CalibrationComparisonRow>(),
        Array.Empty<MarginRow>());
}

/// <summary>深入分析里用到的固定键，避免界面与服务各自硬编码。</summary>
public static class QualityInsightKeys
{
    public const string UnknownProfile = "Unknown";

    /// <summary>余量低于该百分比视为临界。</summary>
    public const double CriticalMarginPercent = 10.0;

    /// <summary>计算相关系数所需的最小样本数。</summary>
    public const int MinCorrelationSamples = 12;

    /// <summary>|r| 达到该值视为强相关，界面高亮。</summary>
    public const double StrongCorrelation = 0.5;
}
