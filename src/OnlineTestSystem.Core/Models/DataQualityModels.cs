using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 正式测试采样值的汇总/处理方法。方法不是写死的：
/// 测试方法（标准/客户要求）与设备验证结果决定采用哪一种，并随测试记录冻结。
/// </summary>
public enum DataQualityMethod
{
    /// <summary>不处理，沿用原始样本直接平均（仅记录检测结果，兼容旧口径）。</summary>
    None = 0,
    /// <summary>剔除被判定为异常/无效的样本后取算术平均。</summary>
    Mean = 1,
    /// <summary>剔除异常样本后取中位数。</summary>
    Median = 2,
    /// <summary>剔除异常样本后取截尾平均。</summary>
    TrimmedMean = 3,
    /// <summary>MAD 异常检测剔除离群点后取算术平均（默认）。</summary>
    MadFilteredMean = 4
}

/// <summary>单个样本或整段序列上出现的数据质量问题。</summary>
[Flags]
public enum DataQualityIssueFlags
{
    None = 0,
    /// <summary>非有限值（NaN/Infinity）。</summary>
    NonFinite = 1 << 0,
    /// <summary>中位数滤波识别出的单点尖峰。</summary>
    Spike = 1 << 1,
    /// <summary>MAD 异常检测识别出的离群点。</summary>
    MadOutlier = 1 << 2,
    /// <summary>时间戳重复（同一时刻或间隔小于去重窗口）。</summary>
    TimestampDuplicate = 1 << 3,
    /// <summary>时间戳过期（相邻样本间隔超过允许上限）。</summary>
    TimestampStale = 1 << 4,
    /// <summary>时间戳倒退/乱序。</summary>
    TimestampOutOfOrder = 1 << 5,
    /// <summary>连续多个采样值完全相同，判断为传感器冻结。</summary>
    SensorFrozen = 1 << 6,
    /// <summary>滑动窗口标准差超过阈值。</summary>
    RollingStdHigh = 1 << 7,
    /// <summary>线性回归斜率超过阈值，判断为持续漂移。</summary>
    Drift = 1 << 8,
    /// <summary>有效样本数不足以形成有效判定。</summary>
    InsufficientValidSamples = 1 << 9,
    /// <summary>连续异常样本数超过阈值，停止有效判定。</summary>
    ConsecutiveOutliers = 1 << 10
}

/// <summary>数据质量报警/问题码常量。</summary>
public static class DataQualityCodes
{
    public const string Spike = "Spike";
    public const string MadOutlier = "MadOutlier";
    public const string NonFinite = "NonFinite";
    public const string TimestampDuplicate = "TimestampDuplicate";
    public const string TimestampStale = "TimestampStale";
    public const string TimestampOutOfOrder = "TimestampOutOfOrder";
    public const string SensorFrozen = "SensorFrozen";
    public const string RollingStdHigh = "RollingStdHigh";
    public const string Drift = "Drift";
    public const string InsufficientValidSamples = "InsufficientValidSamples";
    public const string ConsecutiveOutliers = "ConsecutiveOutliers";
    public const string OutlierDetected = "OutlierDetected";

    public const string SeverityInfo = "Info";
    public const string SeverityWarning = "Warning";
    public const string SeverityCritical = "Critical";
}

/// <summary>
/// 数据质量算法参数。全部参数随测试记录冻结，便于事后解释为何该点被剔除。
/// 默认值仅为初始试验值，实际阈值应结合测试方法与设备验证结果调整。
/// </summary>
public sealed record DataQualityOptions
{
    /// <summary>是否启用数据质量处理层。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>正式测试采用的汇总方法，由测试方法和验证结果决定。</summary>
    public DataQualityMethod FormalMethod { get; init; } = DataQualityMethod.MadFilteredMean;

    /// <summary>中位数滤波窗口（奇数，至少 3）。</summary>
    public int MedianWindowSize { get; init; } = 3;

    /// <summary>截尾平均两端各截去的比例（0~0.49）。</summary>
    public double TrimFraction { get; init; } = 0.34;

    /// <summary>MAD 异常判定阈值（修正 z 分数阈值）。</summary>
    public double MadThreshold { get; init; } = 3.5;

    /// <summary>MAD 到标准差的一致性系数（1.4826）。</summary>
    public double MadScaleFactor { get; init; } = 1.4826;

    /// <summary>MAD 尺度下限相对中位数的比例，避免恒定序列 MAD=0 时阈值退化为 0。</summary>
    public double MadRelativeFloor { get; init; } = 0.01;

    /// <summary>滑动标准差窗口点数。</summary>
    public int RollingWindowSize { get; init; } = 5;

    /// <summary>滑动标准差阈值（相对均值的百分比）。</summary>
    public double RollingStdThresholdPct { get; init; } = 2.0;

    /// <summary>线性回归斜率阈值（相对均值，每样本百分比）。</summary>
    public double SlopeThresholdPctPerSample { get; init; } = 0.5;

    /// <summary>连续相同值达到该数量即判断传感器冻结。</summary>
    public int MaxConsecutiveIdentical { get; init; } = 4;

    /// <summary>判定「相同值」的绝对容差。</summary>
    public double IdenticalEpsilon { get; init; } = 1e-9;

    /// <summary>时间戳去重窗口（毫秒）。</summary>
    public double TimestampDuplicateWindowMs { get; init; } = 10;

    /// <summary>相邻样本时间间隔超过该值即视为过期数据（毫秒）。</summary>
    public double TimestampStaleAfterMs { get; init; } = 5000;

    /// <summary>连续异常样本达到该数量即停止有效判定。</summary>
    public int MaxConsecutiveOutliers { get; init; } = 2;

    /// <summary>有效样本数下限（低于该值停止有效判定）。</summary>
    public int MinValidSamples { get; init; } = 2;

    /// <summary>传感器冻结时是否直接判定为无效（默认仅报警，由测试方法决定是否拦截）。</summary>
    public bool InvalidateOnFrozenSensor { get; init; }

    public static DataQualityOptions Default { get; } = new();

    /// <summary>把非法参数钳制到安全范围，避免外部配置异常导致除零或空序列。</summary>
    public DataQualityOptions Normalized()
    {
        int window = Math.Max(3, MedianWindowSize);
        if (window % 2 == 0) window++;
        return this with
        {
            MedianWindowSize = window,
            TrimFraction = double.IsFinite(TrimFraction) ? Math.Clamp(TrimFraction, 0, 0.49) : 0.34,
            MadThreshold = double.IsFinite(MadThreshold) && MadThreshold > 0 ? MadThreshold : 3.5,
            MadScaleFactor = double.IsFinite(MadScaleFactor) && MadScaleFactor > 0 ? MadScaleFactor : 1.4826,
            MadRelativeFloor = double.IsFinite(MadRelativeFloor) && MadRelativeFloor >= 0 ? MadRelativeFloor : 0.01,
            RollingWindowSize = Math.Max(2, RollingWindowSize),
            RollingStdThresholdPct = double.IsFinite(RollingStdThresholdPct) && RollingStdThresholdPct > 0
                ? RollingStdThresholdPct
                : 2.0,
            SlopeThresholdPctPerSample = double.IsFinite(SlopeThresholdPctPerSample) && SlopeThresholdPctPerSample > 0
                ? SlopeThresholdPctPerSample
                : 0.5,
            MaxConsecutiveIdentical = Math.Max(2, MaxConsecutiveIdentical),
            IdenticalEpsilon = double.IsFinite(IdenticalEpsilon) && IdenticalEpsilon >= 0 ? IdenticalEpsilon : 1e-9,
            TimestampDuplicateWindowMs = double.IsFinite(TimestampDuplicateWindowMs) && TimestampDuplicateWindowMs >= 0
                ? TimestampDuplicateWindowMs
                : 10,
            TimestampStaleAfterMs = double.IsFinite(TimestampStaleAfterMs) && TimestampStaleAfterMs > 0
                ? TimestampStaleAfterMs
                : 5000,
            MaxConsecutiveOutliers = Math.Max(1, MaxConsecutiveOutliers),
            MinValidSamples = Math.Max(1, MinValidSamples)
        };
    }
}

/// <summary>一条数据质量报警。会写入测试事件、报告与归档，供现场与追溯使用。</summary>
public sealed record DataQualityAlarm(
    string Code,
    string Signal,
    string Step,
    string Stage,
    string Severity,
    string Message,
    string Detail,
    int Sequence = 0);

/// <summary>单个信号的原始采样序列及其上下文。</summary>
public sealed record DataQualitySeriesInput(
    string Signal,
    IReadOnlyList<double> Values)
{
    /// <summary>可选参考基线（如稳定等待阶段的样本），用于在正式采样点数较少时识别离群点。</summary>
    public IReadOnlyList<double>? ReferenceValues { get; init; }

    /// <summary>每个样本的采集时间戳，用于重复/过期/乱序检查。</summary>
    public IReadOnlyList<DateTimeOffset>? Timestamps { get; init; }

    /// <summary>每个样本相对测试开始的毫秒数。</summary>
    public IReadOnlyList<long>? ElapsedMs { get; init; }
}

/// <summary>单个样本的数据质量评估结果（保留原始值与处理后值）。</summary>
public sealed record DataQualitySampleAssessment(
    string Signal,
    int Sequence,
    double RawValue,
    double ProcessedValue,
    double? MedianFilteredValue,
    double? MadScore,
    bool IsOutlier,
    bool IsDiscarded,
    DataQualityIssueFlags Issues,
    string Reason);

/// <summary>一段信号序列的数据质量评估与汇总结果。</summary>
public sealed class DataQualitySeriesResult
{
    public string Signal { get; set; } = string.Empty;
    public string Step { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public int SampleCount { get; set; }
    public int AcceptedCount { get; set; }
    public int RejectedCount { get; set; }
    public double RawMean { get; set; }
    public double ProcessedMean { get; set; }
    public double Median { get; set; }
    public double TrimmedMean { get; set; }
    public double? MadScale { get; set; }
    public double? RollingStdPct { get; set; }
    public double? SlopePctPerSample { get; set; }
    public int MaxConsecutiveOutliers { get; set; }
    public int MaxConsecutiveIdentical { get; set; }
    public bool HasFrozenSensor { get; set; }
    public bool IsValidJudgement { get; set; } = true;
    public string InvalidReason { get; set; } = string.Empty;
    public string IssueFlags { get; set; } = string.Empty;
    public List<DataQualityAlarm> Alarms { get; set; } = new();

    /// <summary>逐样本明细；归档与数据库已有逐样本字段，不重复写入 JSON。</summary>
    [JsonIgnore]
    public IReadOnlyList<DataQualitySampleAssessment> Samples { get; set; } =
        Array.Empty<DataQualitySampleAssessment>();

    /// <summary>剔除后保留的原始值（用于真空最大值等非均值汇总）。</summary>
    [JsonIgnore]
    public IReadOnlyList<double> AcceptedValues { get; set; } = Array.Empty<double>();

    /// <summary>逐样本处理后值。</summary>
    [JsonIgnore]
    public IReadOnlyList<double> ProcessedValues { get; set; } = Array.Empty<double>();
}

/// <summary>单个步骤/阶段的采样质量汇总。</summary>
public sealed class DataQualityStepReport
{
    public string Step { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public bool IsValidJudgement { get; set; } = true;
    public string InvalidReason { get; set; } = string.Empty;
    public List<DataQualitySeriesResult> Series { get; set; } = new();
}

/// <summary>一次测试的数据质量报告：算法参数、方法、逐信号结果与报警。</summary>
public sealed class DataQualityReport
{
    public string Version { get; set; } = "DQ-1.0";
    public DataQualityMethod FormalMethod { get; set; }
    public DataQualityOptions Options { get; set; } = DataQualityOptions.Default;
    public bool IsValidJudgement { get; set; } = true;
    public string InvalidReason { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public List<DataQualityStepReport> Steps { get; set; } = new();
    public List<DataQualityAlarm> Alarms { get; set; } = new();
}

/// <summary>在线采样监视器返回的单点观察结果。</summary>
public sealed record DataQualityObservation(
    string Signal,
    int Sequence,
    double Value,
    DataQualityIssueFlags Issues,
    int ConsecutiveIdentical,
    double? RollingStdPct,
    double? SlopePctPerSample,
    IReadOnlyList<DataQualityAlarm> Alarms);
