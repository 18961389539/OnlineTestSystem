namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 专业报告模板类型。七类模板覆盖出厂检验、批次交付、日常点检、设备验收、仪器管理、FAT 与 SAT。
/// 枚举值写入数据库与报告存根，禁止调整已有数值。
/// </summary>
public enum ReportTemplateKind
{
    SingleUnitInspection = 0,
    BatchDelivery = 1,
    StandardSampleCheck = 2,
    EquipmentRepeatability = 3,
    Calibration = 4,
    FAT = 5,
    SAT = 6
}

/// <summary>报告模板元数据：编码、版本与英文默认标题（界面标题由三语资源覆盖）。</summary>
public sealed record ReportTemplateInfo(
    ReportTemplateKind Kind,
    string Code,
    string Version,
    string DefaultTitle);

public static class ReportTemplateCatalog
{
    public const string CurrentVersion = "1.0";

    public static IReadOnlyList<ReportTemplateInfo> All { get; } = new[]
    {
        new ReportTemplateInfo(ReportTemplateKind.SingleUnitInspection, "SingleUnitInspection", CurrentVersion, "Single Unit Inspection Report"),
        new ReportTemplateInfo(ReportTemplateKind.BatchDelivery, "BatchDelivery", CurrentVersion, "Batch Delivery Report"),
        new ReportTemplateInfo(ReportTemplateKind.StandardSampleCheck, "StandardSampleCheck", CurrentVersion, "Standard Sample Check Report"),
        new ReportTemplateInfo(ReportTemplateKind.EquipmentRepeatability, "EquipmentRepeatability", CurrentVersion, "Equipment Repeatability Report"),
        new ReportTemplateInfo(ReportTemplateKind.Calibration, "Calibration", CurrentVersion, "Calibration Report"),
        new ReportTemplateInfo(ReportTemplateKind.FAT, "FAT", CurrentVersion, "Factory Acceptance Test Report"),
        new ReportTemplateInfo(ReportTemplateKind.SAT, "SAT", CurrentVersion, "Site Acceptance Test Report")
    };

    public static ReportTemplateInfo Get(ReportTemplateKind kind)
        => All.FirstOrDefault(x => x.Kind == kind) ?? All[0];

    public static string VersionOf(ReportTemplateKind kind) => Get(kind).Version;

    public static string CodeOf(ReportTemplateKind kind) => Get(kind).Code;
}

/// <summary>
/// 报告行判定状态。刻意与引擎内部的 <see cref="JudgementStatus"/> 分开：
/// 引擎只有 Ok/Ng/NotTested，报告需要表达无法判定、数据无效、设备故障与跳过等现场语义。
/// </summary>
public enum ReportItemStatus
{
    Pass = 0,
    Fail = 1,
    Uncertain = 2,
    Invalid = 3,
    Error = 4,
    Skipped = 5
}

/// <summary>
/// 报告原因码。按用户约定使用 camelCase，供筛选、统计与审计引用；
/// 展示文案由三语资源按 code 映射，禁止把中文/英文句子直接写进数据库。
/// </summary>
public static class ReportReasonCodes
{
    public const string OutOfUpperLimit = "outOfUpperLimit";
    public const string OutOfLowerLimit = "outOfLowerLimit";
    public const string MissingMeasurement = "missingMeasurement";
    public const string EquipmentFault = "equipmentFault";
    public const string DeclaredValueExceeded = "declaredValueExceeded";
    public const string InvalidData = "invalidData";
    public const string Skipped = "skipped";
    public const string ManualReject = "manualReject";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        OutOfUpperLimit, OutOfLowerLimit, MissingMeasurement, EquipmentFault,
        DeclaredValueExceeded, InvalidData, Skipped, ManualReject
    };
}

/// <summary>报告中的单个步骤判定项。数值与限值均以字符串保存，保证历史报告口径不随格式变化。</summary>
public sealed record ReportStepItem(
    string Key,
    string Label,
    string MeasuredValue,
    string Unit,
    string? LowerLimit,
    string? UpperLimit,
    ReportItemStatus Status,
    string? ReasonCode = null,
    string? Note = null)
{
    public bool HasLimits => LowerLimit != null || UpperLimit != null;

    public string LimitsText => (LowerLimit, UpperLimit) switch
    {
        (not null, not null) => $"{LowerLimit} ~ {UpperLimit}",
        (not null, null) => $"≥ {LowerLimit}",
        (null, not null) => $"≤ {UpperLimit}",
        _ => "—"
    };
}

/// <summary>一个测试步骤的判定详情：步骤名 + 该步骤全部判定项 + 汇总状态。</summary>
public sealed record ReportStepResult(
    string Step,
    string StepName,
    IReadOnlyList<ReportStepItem> Items,
    ReportItemStatus Status)
{
    public bool HasFail => Items.Any(x => x.Status == ReportItemStatus.Fail);

    public bool HasJudgedItems => Items.Any(x => x.Status is not ReportItemStatus.Skipped);
}

/// <summary>
/// 原始采样点。现有引擎每步采集 3 个点（不改变采样节拍），
/// 报告用这些点绘制步骤级曲线并保留每个点的环境与电参数，满足追溯要求。
/// </summary>
public sealed record ReportSamplePoint(
    string Step,
    int Sequence,
    long ElapsedMs,
    double? VoltageV,
    double? CurrentA,
    double? PowerW,
    double? FrequencyHz,
    double? PressureKpa,
    double? FlowLps);

/// <summary>报告中的仪器台账信息。</summary>
public sealed record ReportInstrumentInfo(
    string Name,
    string Model,
    string SerialNumber,
    string? CalibrationCertificateNo = null,
    DateTime? CalibrationValidUntil = null);

/// <summary>报告中的标定信息（来自标定档与站配置，随报告冻结）。</summary>
public sealed record ReportCalibrationInfo(
    string ProfileKey,
    string CertificateNo,
    DateTime? CalibratedAt,
    DateTime? ValidUntil,
    string Laboratory,
    string StandardDeviceModel,
    string StandardDeviceSerialNumber,
    double? UncertaintyPct,
    double KP2,
    double KEta,
    double KOpenQ,
    double KOpenCur,
    double KOpenPow,
    double KShutH,
    double KRpm,
    double StandardVoltage)
{
    public bool IsExpired(DateTime at) => ValidUntil.HasValue && ValidUntil.Value.Date < at.Date;

    public bool HasCertificate => !string.IsNullOrWhiteSpace(CertificateNo);
}

/// <summary>报告抬头的公司、设备、工位与标准信息。生成报告时从站配置读取并快照到签发记录。</summary>
public sealed record ReportStationInfo(
    string CompanyName,
    string CompanyAddress,
    string CompanyContact,
    string LogoPath,
    string DeviceCode,
    string StationCode,
    string LineCode,
    string StandardName,
    string StandardVersion,
    string MethodNumber);

// 环境明细复用 ReportModels.cs 的 ReportEnvironmentInfo（v3.7 已包含原始值、
// 参与计算值、来源、质量与替代原因），专业报告不再另造一份，避免两套口径。

/// <summary>试验电源信息：设定值、实测值与全程最大偏差。</summary>
public sealed record ReportSupplyInfo(
    string Device,
    double SetVoltageV,
    double SetFrequencyHz,
    double SetCurrentLimitA,
    double? MeasuredVoltageV,
    double? MeasuredFrequencyHz,
    double? MaxVoltageDeviationPct,
    double? MaxFrequencyDeviationPct,
    bool? WithinTolerance,
    string SerialNumber,
    bool BatterySubstitute);

/// <summary>批量报告中的单台产品行。</summary>
public sealed record ReportProductRow(
    string Sn,
    string ModelName,
    int LineNum,
    DateTime TestTime,
    string Result,
    string OperatorName,
    string NgSummary);

/// <summary>批量报告汇总。</summary>
public sealed record ReportBatchSummary(
    int TotalCount,
    int PassCount,
    int FailCount,
    double YieldPercent,
    DateTime From,
    DateTime To,
    string ModelName,
    string BatchNo,
    IReadOnlyList<ReportProductRow> Records);

/// <summary>重复性报告中的单项统计。</summary>
public sealed record ReportStatisticRow(
    string ItemKey,
    string Label,
    string Unit,
    int SampleCount,
    double Mean,
    double StandardDeviation,
    double Minimum,
    double Maximum,
    double Range,
    double? LowerLimit,
    double? UpperLimit,
    double? Cpk,
    int PassCount,
    int FailCount);

/// <summary>设备重复性报告汇总。</summary>
public sealed record ReportStatisticsSummary(
    string StandardSampleSn,
    string ModelName,
    int RecordCount,
    DateTime From,
    DateTime To,
    IReadOnlyList<ReportStatisticRow> Rows);

/// <summary>FAT / SAT 验收项。Result 存 ReportItemStatus 名称，便于报告与审计统一。</summary>
public sealed record ReportAcceptanceRow(
    string No,
    string Item,
    string Requirement,
    string Measured,
    ReportItemStatus Status,
    string Remark);

/// <summary>不合格原因：步骤 + 项目 + reasonCode + 可读说明。</summary>
public sealed record ReportNgReason(
    string Step,
    string Item,
    string ReasonCode,
    string Detail);

/// <summary>
/// 专业报告渲染数据。所有字段都在生成时冻结，后续修改站配置或配方不影响已签发报告。
/// </summary>
public sealed record ProfessionalReportData(
    string ReportNo,
    ReportTemplateKind TemplateKind,
    string TemplateVersion,
    DateTime GeneratedAt,
    string GeneratedBy,
    string OperatorName,
    string ReviewerName,
    string Status,
    string? CustomerName,
    string? ProjectName,
    string? BatchNo,
    string? Remarks,
    ReportStationInfo Station,
    IReadOnlyList<ReportProductRow> Products,
    IReadOnlyList<ReportStepResult> StepResults,
    IReadOnlyList<ReportSamplePoint> SamplePoints,
    IReadOnlyList<ReportDeclaredRow> DeclaredRows,
    IReadOnlyList<ReportNgReason> NgReasons,
    string OverallResult,
    ReportEnvironmentInfo Environment,
    ReportSupplyInfo Supply,
    ReportCalibrationInfo Calibration,
    IReadOnlyList<ReportInstrumentInfo> Instruments,
    ReportBatchSummary? BatchSummary,
    ReportStatisticsSummary? Statistics,
    IReadOnlyList<ReportAcceptanceRow>? AcceptanceRows,
    IReadOnlyList<ReportRow> Rows,
    string? PrimaryRecordId = null,
    ReportVerdictInfo? Verdict = null)
{
    public bool IsPass => string.Equals(OverallResult, "OK", StringComparison.OrdinalIgnoreCase);

    public bool HasSamples => SamplePoints.Count > 0;

    public bool HasNg => NgReasons.Count > 0;

    public bool HasDeclared => DeclaredRows.Count > 0;

    public bool IsBatch => TemplateKind is ReportTemplateKind.BatchDelivery
        or ReportTemplateKind.EquipmentRepeatability
        or ReportTemplateKind.StandardSampleCheck
        or ReportTemplateKind.FAT
        or ReportTemplateKind.SAT;

    public string TemplateName => ReportTemplateCatalog.Get(TemplateKind).DefaultTitle;
}

/// <summary>
/// 报告生成请求：模板 + 数据范围 + 客户/项目信息。
/// RecordId 为空时按 SN / 日期范围选记录；FAT/SAT 的验收项由界面传入。
/// </summary>
public sealed record ReportRequest(
    ReportTemplateKind TemplateKind,
    DateTime From,
    DateTime To,
    string? RecordId = null,
    string? Sn = null,
    string? ModelName = null,
    string? BatchNo = null,
    string? CustomerName = null,
    string? ProjectName = null,
    string? Remarks = null,
    int MaxRecords = 50,
    IReadOnlyList<ReportAcceptanceRow>? AcceptanceRows = null);

/// <summary>
/// 报告站配置（单行表）。公司信息全站一套；设备编号、工位编号与仪器台账支持独立维护。
/// </summary>
public class ReportStationProfile
{
    public int Id { get; set; }

    public string CompanyName { get; set; } = string.Empty;
    public string CompanyAddress { get; set; } = string.Empty;
    public string CompanyContact { get; set; } = string.Empty;
    public string LogoPath { get; set; } = string.Empty;

    public string DeviceCode { get; set; } = string.Empty;
    public string StationCode { get; set; } = string.Empty;
    public string LineCode { get; set; } = string.Empty;

    public string IoModel { get; set; } = string.Empty;
    public string IoSerialNumber { get; set; } = string.Empty;
    public string PowerMeterModel { get; set; } = string.Empty;
    public string PowerMeterSerialNumber { get; set; } = string.Empty;
    public string PressureMeterModel { get; set; } = string.Empty;
    public string PressureMeterSerialNumber { get; set; } = string.Empty;
    public string TempHumiModel { get; set; } = string.Empty;
    public string TempHumiSerialNumber { get; set; } = string.Empty;

    public string StandardVersion { get; set; } = string.Empty;
    public string MethodNumber { get; set; } = string.Empty;

    public string ReportNoPrefix { get; set; } = "RPT";
    public string TemplateVersion { get; set; } = ReportTemplateCatalog.CurrentVersion;

    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// 报告签发记录：报告编号、模板版本、生成人、审核人、文件哈希与生成时快照。
/// 同一测试记录可生成多种模板报告，但同一报告编号只能存在一份文件。
/// </summary>
public class ReportIssuance
{
    public int Id { get; set; }
    public string ReportNo { get; set; } = string.Empty;
    public ReportTemplateKind TemplateKind { get; set; }
    public string TemplateVersion { get; set; } = string.Empty;

    /// <summary>单台报告关联的测试记录号；批量/汇总模板为空。</summary>
    public string RecordId { get; set; } = string.Empty;

    /// <summary>批量报告的批次/范围键，如 "20261201~20261230|C3003-B3"。</summary>
    public string BatchKey { get; set; } = string.Empty;

    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public string GeneratedBy { get; set; } = string.Empty;
    public string ReviewedBy { get; set; } = string.Empty;
    public DateTime? ReviewedAt { get; set; }

    /// <summary>Draft / Issued / Voided。</summary>
    public string Status { get; set; } = "Issued";

    public string FilePath { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>生成时的站配置与报告数据快照（JSON），保证历史报告可重现。</summary>
    public string SnapshotJson { get; set; } = string.Empty;
}