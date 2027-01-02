namespace OnlineTestSystem.Core.Models;

/// <summary>空气性能曲线统计使用的固定键与阈值，避免服务与界面各自硬编码。</summary>
public static class QualityCurveKeys
{
    // 孔位分项指标键（与曲线点字段对应）
    public const string MetricFlow = "Q";
    public const string MetricInletPower = "P2";
    public const string MetricEfficiency = "Eta";
    public const string MetricVacuum = "Vacuum";

    // 曲线级特征键
    public const string FeatureMaxAirPower = "MaxP2Cal";
    public const string FeatureMaxFlow = "MaxFlowCal";
    public const string FeaturePeakFlow = "PeakFlow";
    public const string FeaturePeakInletPower = "PeakInletPower";
    public const string FeatureClosedVacuum = "ClosedVacuum";
    public const string FeatureFullness = "CurveFullness";
    public const string FeatureDeviation = "CurveDeviation";

    // 异常曲线类型
    public const string AnomalyNoCurve = "NoCurve";
    public const string AnomalyInsufficientPoints = "InsufficientPoints";
    public const string AnomalyMissingHole = "MissingHole";
    public const string AnomalyFlowOrder = "FlowOrder";
    public const string AnomalyShapeFit = "ShapeFit";
    public const string AnomalyDeviationOutlier = "DeviationOutlier";

    /// <summary>单点 P2 相对同组均值曲线的偏差超过该百分比（占组内均值曲线峰值）记为偏离异常。</summary>
    public const double DeviationOutlierPercent = 15.0;

    /// <summary>相邻孔径间风量倒挂超过较大孔风量的该百分比记为顺序异常。</summary>
    public const double FlowOrderTolerancePercent = 5.0;

    /// <summary>P2–Q 二次拟合 R² 低于该值记为曲线形状异常。</summary>
    public const double ShapeFitMinR2 = 0.70;

    /// <summary>计算曲线形状（R²）所需的最少曲线点数。</summary>
    public const int MinPointsForShape = 4;

    /// <summary>计算完整曲线特征（饱满度）所需的最少曲线点数。</summary>
    public const int MinPointsForCurve = 3;

    /// <summary>每组最多返回的异常明细条数（计数仍为全量）。</summary>
    public const int MaxAnomaliesPerGroup = 200;
}

/// <summary>单个孔径（测试步骤）的曲线点描述统计。</summary>
public sealed record CurveHoleStat(
    double HoleSizeMm,
    string Step,
    int Count,
    double MeanFlow,
    double StdFlow,
    double MeanInletPower,
    double StdInletPower,
    double MeanEfficiency,
    double StdEfficiency,
    double? MeanVacuum,
    double? StdVacuum);

/// <summary>单个孔径 × 指标的过程能力行；只有该步骤的该项参与判定且限值有效时才会生成。</summary>
public sealed record CurveHoleCapabilityRow(
    string ModelName,
    double HoleSizeMm,
    string Step,
    string MetricKey,
    string Unit,
    int Count,
    double Mean,
    double StdDev,
    double? Lsl,
    double? Usl,
    double? Cp,
    double? Cpk,
    double? Pp,
    double? Ppk,
    string SpecVersionKey)
{
    public bool HasLimits => Lsl.HasValue && Usl.HasValue;

    public CapabilityMethod Method { get; init; } = CapabilityMethod.Normal;

    public bool IsNonNormalPercentile => Method == CapabilityMethod.NonNormalPercentile;

    public double? CpkLower { get; init; }
    public double? CpkUpper { get; init; }
    public double? PpkLower { get; init; }
    public double? PpkUpper { get; init; }
    public double? NonNormalPp { get; init; }
    public double? NonNormalPpk { get; init; }
}

/// <summary>曲线级派生特征（记录级）的组内统计。</summary>
public sealed record CurveFeatureRow(
    string FeatureKey,
    string Unit,
    int Count,
    double Mean,
    double StdDev,
    double Min,
    double Max,
    double P5,
    double P95,
    string SpecVersionKey);

/// <summary>一条异常曲线记录。结构化字段供界面本地化拼文案，Message 为语言无关技术摘要。</summary>
public sealed record CurveAnomalyRow(
    string Kind,
    string RecId,
    string Sn,
    DateTime Time,
    string ModelName,
    string SpecVersionKey,
    string? MetricKey,
    double? HoleSizeMm,
    double? Value,
    double? Threshold,
    string Message);

/// <summary>异常类型计数。</summary>
public sealed record CurveAnomalyCount(string Kind, int Count);

/// <summary>一个「机型 × 标准 × 规格版本」的曲线统计分组。</summary>
public sealed record CurveGroupSummary(
    string GroupKey,
    string ModelName,
    string Standard,
    string SpecVersionKey,
    string VersionLabel,
    DateTime SpecFrom,
    string FlowUnit,
    string VacuumUnit,
    int RecordCount,
    int CurveRecordCount,
    int NoCurveCount,
    IReadOnlyList<CurveHoleStat> Holes,
    IReadOnlyList<CurveHoleCapabilityRow> Capabilities,
    IReadOnlyList<CurveFeatureRow> Features,
    IReadOnlyList<CurveAnomalyRow> Anomalies,
    int AnomalyTotal,
    IReadOnlyList<CurveAnomalyCount> AnomalyCounts);

/// <summary>空气性能曲线统计的完整结果。</summary>
public sealed record QualityCurveReport(
    DateTime From,
    DateTime To,
    string? ModelName,
    string? Standard,
    int TotalRecords,
    int FormalRecords,
    int ExcludedNonFormal,
    int RecordsWithCurve,
    int RecordsWithoutCurve,
    IReadOnlyList<CurveGroupSummary> Groups)
{
    public bool HasData => Groups.Count > 0;

    public bool HasCurveData => RecordsWithCurve > 0;

    public static QualityCurveReport Empty(
        DateTime from,
        DateTime to,
        string? modelName,
        string? standard,
        int totalRecords = 0,
        int formalRecords = 0,
        int excludedNonFormal = 0)
        => new(
            from,
            to,
            modelName,
            standard,
            totalRecords,
            formalRecords,
            excludedNonFormal,
            0,
            formalRecords,
            Array.Empty<CurveGroupSummary>());
}
