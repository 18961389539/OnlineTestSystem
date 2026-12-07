namespace OnlineTestSystem.Core.Models;

/// <summary>主动质量预警的类型。数值/名称都会落库，改名需配套迁移。</summary>
public enum QualityAlertKind
{
    /// <summary>连续偏移：连续多点落在中心线同一侧，说明过程均值发生了移动。</summary>
    ContinuousShift = 0,

    /// <summary>波动异常：相邻点的移动极差越过上控制限，说明过程波动变大。</summary>
    VolatilitySpike = 1,

    /// <summary>不良突增：连续多台 NG，需要立即停机排查。</summary>
    NgSpike = 2,

    /// <summary>单点越界：有单点越过 ±3σ 控制限。</summary>
    BeyondLimits = 3
}

/// <summary>预警级别：Warning 需要关注，Critical 需要立即处置。</summary>
public enum QualityAlertSeverity
{
    Warning = 0,
    Critical = 1
}

/// <summary>
/// 预警处置状态。Open 待确认；Acknowledged 已确认但异常仍在观察；
/// Resolved 已处置闭环（同一异常再次复现时会新开一条）。
/// </summary>
public enum QualityAlertStatus
{
    Open = 0,
    Acknowledged = 1,
    Resolved = 2
}

/// <summary>
/// 质量预警记录。AlertKey 决定去重：同一机型 + 测量项 + 类型的持续异常只保留一条，
/// 由 LastSeenAt / ViolationCount 反映最新一次扫描的结果；确认或处置后再次复现才新增记录。
/// </summary>
public class QualityAlert
{
    public int Id { get; set; }

    /// <summary>去重键：Kind|ModelName|ItemKey（复现的新记录追加 #时间戳）。</summary>
    public string AlertKey { get; set; } = string.Empty;

    public QualityAlertKind Kind { get; set; }
    public QualityAlertSeverity Severity { get; set; }
    public QualityAlertStatus Status { get; set; } = QualityAlertStatus.Open;

    public string ModelName { get; set; } = string.Empty;

    /// <summary>SPC 项键（Q/OpenPower/...）；NG 突增为空。</summary>
    public string ItemKey { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    /// <summary>规则键，供界面本地化文案使用。</summary>
    public string RuleKey { get; set; } = string.Empty;

    public DateTime DetectedAt { get; set; } = DateTime.Now;
    public DateTime LastSeenAt { get; set; } = DateTime.Now;
    public DateTime WindowStart { get; set; }
    public DateTime WindowEnd { get; set; }

    /// <summary>参与本次判定的样本数。</summary>
    public int SampleCount { get; set; }

    /// <summary>本次命中的异常点/台数（越界点数、连续点数或连续 NG 台数）。</summary>
    public int ViolationCount { get; set; }

    // ── SPC 控制线；NG 突增时均为空 ──────────────────────────────────────
    public double? CenterLine { get; set; }
    public double? Ucl { get; set; }
    public double? Lcl { get; set; }

    /// <summary>触发点的值（SPC）或连续 NG 台数（NG 突增）。</summary>
    public double? Value { get; set; }

    /// <summary>语言无关的技术摘要，供导出与审计；界面按字段本地化展示。</summary>
    public string Message { get; set; } = string.Empty;

    public string AcknowledgedBy { get; set; } = string.Empty;
    public DateTime? AcknowledgedAt { get; set; }
    public string Disposition { get; set; } = string.Empty;
    public string ResolvedBy { get; set; } = string.Empty;
    public DateTime? ResolvedAt { get; set; }

    public bool IsOpen => Status == QualityAlertStatus.Open;

    public bool IsCritical => Severity == QualityAlertSeverity.Critical;

    /// <summary>已闭环的预警不再计入待办。</summary>
    public bool IsClosed => Status == QualityAlertStatus.Resolved;
}

/// <summary>规则键：界面据此拼本地化描述。</summary>
public static class QualityAlertRules
{
    /// <summary>单点越过 ±3σ 控制限。</summary>
    public const string BeyondLimits = "BeyondLimits";

    /// <summary>连续多点位于中心线同一侧。</summary>
    public const string RunShift = "RunShift";

    /// <summary>移动极差越过上控制限。</summary>
    public const string MovingRange = "MovingRange";

    /// <summary>连续多台 NG。</summary>
    public const string NgRun = "NgRun";
}

/// <summary>
/// 预警判定阈值。默认值对应常用的休哈特控制图/西方电气判异准则：
/// ±3σ 判越界、连续 7 点同侧判偏移、移动极差 D4（n=2，3.267）判波动异常。
/// </summary>
public sealed record AlertRuleSettings(
    int MinSamples = 12,
    double SigmaLimit = 3.0,
    int RunLength = 7,
    int NgRunLength = 3)
{
    public static AlertRuleSettings Default { get; } = new();
}

/// <summary>控制图上的一个点。IsViolation 为真表示该点命中了判异规则。</summary>
public sealed record SpcPoint(int Index, DateTime Time, double Value, bool IsViolation, string RuleKey);

/// <summary>
/// X-MR 控制图（单值 + 移动极差）：中心线与上/下控制限按移动极差法估计组内标准差。
/// 与过程能力表口径一致，便于「控制图判异常 → Cpk 判能力」串起来看。
/// </summary>
public sealed record SpcChart(
    string ModelName,
    string ItemKey,
    string Unit,
    int SampleCount,
    double CenterLine,
    double Sigma,
    double Ucl,
    double Lcl,
    double MrBar,
    double MrUcl,
    IReadOnlyList<SpcPoint> Points)
{
    public bool HasPoints => Points.Count > 0;
}

/// <summary>预警查询条件。From/To 为闭区间日期，内部按整天处理。</summary>
public sealed record QualityAlertQuery(
    DateTime? From = null,
    DateTime? To = null,
    string? ModelName = null,
    QualityAlertStatus? Status = null,
    QualityAlertSeverity? Severity = null,
    int MaxRows = 200);

/// <summary>预警概览计数，供页面顶部提示用。</summary>
public sealed record QualityAlertSummary(int OpenCritical, int OpenWarning, int Acknowledged, int Total)
{
    public int Open => OpenCritical + OpenWarning;

    public bool HasOpen => Open > 0;
}

/// <summary>一次预警扫描的结果。</summary>
public sealed record QualityAlertScanResult(
    int Created,
    int Updated,
    int Total,
    IReadOnlyList<QualityAlert> Alerts);

/// <summary>只落库不读列表的扫描结果（自动扫描用，避免每次白拉上千条预警）。</summary>
public sealed record QualityAlertScanCounts(int Created, int Updated)
{
    public bool HasNew => Created > 0;
}
