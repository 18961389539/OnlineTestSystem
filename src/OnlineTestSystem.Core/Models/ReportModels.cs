using System.Globalization;

namespace OnlineTestSystem.Core.Models;

/// <summary>报告数值状态：区分真实测量（含 0）、未测试、无效、跳过与仪器异常。</summary>
public enum MeasurementStatus
{
    /// <summary>实际测量值（0 也是有效实测值）。</summary>
    Measured,
    /// <summary>未测试（步骤未启用或历史记录未包含该数据）。</summary>
    Untested,
    /// <summary>测量无效（如历史效率字符串歧义、非有限值）。</summary>
    Invalid,
    /// <summary>步骤被跳过。</summary>
    Skipped,
    /// <summary>仪器异常导致无有效读数。</summary>
    Error
}

/// <summary>
/// 统一的报告数值对象：PDF、Excel、历史页面共用同一份数据与状态口径。
/// Value 仅在 Status=Measured 时有意义；真实 0 与未测试/无效必须区分。
/// </summary>
public sealed record ReportMeasurement(
    double? Value,
    string Unit,
    MeasurementStatus Status,
    string? ErrorCode = null)
{
    public bool IsMeasured
        => Status == MeasurementStatus.Measured && Value.HasValue && double.IsFinite(Value.Value);

    /// <summary>展示文本：实测值按格式输出（0 输出 0），其余状态输出约定符号“—”。</summary>
    public string Display(string format = "0.##", CultureInfo? culture = null)
        => IsMeasured
            ? Value!.Value.ToString(format, culture ?? CultureInfo.InvariantCulture)
            : "—";
}

/// <summary>
/// 一条记录里的单个测量项（数值口径）。
/// 报告按它排版成 <see cref="ReportRow"/>，质量统计按它做 Pareto 与过程能力，
/// 两边共用同一套「启用步骤 + 限值来源」判定，避免统计与报告各算一遍出现偏差。
/// </summary>
public sealed record MeasuredItem(
    string Key,
    double Value,
    string Unit,
    double Lo,
    double Hi,
    bool HasLimits,
    JudgementStatus Status,
    /// <summary>false 表示原始测量值无效（例如历史效率字符串歧义），不得按 0 参与报表或统计。</summary>
    bool IsValidData = true,
    MeasurementStatus MeasurementStatus = MeasurementStatus.Measured,
    string? ErrorCode = null);

/// <summary>报告中的一行测量项。Lo/Hi 为空表示该测量项不参与判定。</summary>
public sealed record ReportRow(
    string Key,
    string Label,
    string Value,
    string Unit,
    string? Lo,
    string? Hi,
    JudgementStatus Status)
{
    public bool HasLimits => Lo != null && Hi != null;

    public string RangeText => HasLimits ? $"{Lo} ~ {Hi}" : "—";

    /// <summary>统一数值对象；PDF/Excel/历史页共用。</summary>
    public ReportMeasurement? Measurement { get; init; }
}

/// <summary>
/// 欧标生态设计（如 (EU) 666/2013）申报值核查的一行：实测值 vs 申报值 vs 允许范围。
/// </summary>
public sealed record ReportDeclaredRow(
    string Key,
    string Measured,
    string Declared,
    string Allowed,
    bool Passed);

/// <summary>
/// 报告中的环境数据明细（v3.7）：同时给出原始测量值、实际参与计算值、
/// 替代原因、传感器编号与采集时间。默认值参与计算时报告必须能自证。
/// </summary>
public sealed record ReportEnvironmentInfo(
    double? TemperatureC,
    double? HumidityRh,
    double? PressureKpa,
    double? RawTemperatureC,
    double? RawHumidityRh,
    double? RawPressureKpa,
    string Quality,
    string Source,
    string? Policy,
    string? Requirement,
    string? ReasonCode,
    string? SensorId,
    DateTimeOffset? SampledAt,
    bool UsesFallback,
    bool? MeetsRequirement,
    string? Summary);

/// <summary>
/// 报告中的测试终态（v3.8）：终态标签、原因码与判定覆盖度统计。
/// 仅测量/无效/未完成也必须出现在报告中，不能被当成普通合格结果。
/// </summary>
public sealed record ReportVerdictInfo(
    string Verdict,
    string Label,
    string ReasonCode,
    int PlannedSteps,
    int CompletedSteps,
    int RequiredJudgements,
    int ActualJudgements,
    int InvalidMeasurements,
    int MissingJudgements,
    string Summary);

/// <summary>
/// 单台报告的全部展示数据。刻意做成纯数据记录：Core 不引用 WPF，
/// PDF 生成与界面预览共用同一份数据，避免两处各算一遍导致数字不一致。
/// </summary>
public sealed record TestReportData(
    string ReportNo,
    string Sn,
    string ModelName,
    int LineNum,
    DateTime TestTime,
    string Result,
    string FlowUnit,
    double? EnvTempC,
    double? EnvHumiRh,
    double? EnvPressureKpa,
    string? CalibrationProfile,
    IReadOnlyList<ReportRow> Rows,
    IReadOnlyList<string> NgItems,
    DateTime GeneratedAt,
    string SoftwareVersion,
    // ── 适用标准与供电条件（v3.5）────────────────────────────────────
    string Standard = "CN",
    string? StandardMethod = null,
    string? SupplySummary = null,
    IReadOnlyList<ReportDeclaredRow>? DeclaredRows = null,
    // ── 电池产品 / 额定电压范围 / 申报值判定（v3.6）──────────────────
    bool IsBatteryProduct = false,
    double? RatedVoltageMin = null,
    double? RatedVoltageMax = null,
    double? TestVoltage = null,
    bool DeclaredInJudgement = false,
    // ── 环境数据质量与替代明细（v3.7）────────────────────────────────
    ReportEnvironmentInfo? Environment = null,
    // ── 测试终态与判定覆盖度（v3.8）──────────────────────────────────
    ReportVerdictInfo? Verdict = null)
{
    public bool IsOk => string.Equals(Result, "OK", StringComparison.OrdinalIgnoreCase);

    public bool HasDeclaredValues => DeclaredRows is { Count: > 0 };

    public bool? DeclaredWithinTolerance => DeclaredRows is { Count: > 0 }
        ? DeclaredRows.All(x => x.Passed)
        : null;
}

/// <summary>
/// 报告文案。由 UI 层按当前语言解析后传入，Core/Data 不查资源字典，
/// 保证后台线程生成 PDF 时也不会触碰 WPF 的 Dispatcher 资源。
/// </summary>
public sealed record ReportTexts(
    string Title,
    string ReportNo,
    string ProductInfo,
    string TestConditions,
    string Measurements,
    string Conclusion,
    string Remarks,
    string Signature,
    string Sn,
    string Model,
    string Line,
    string TestTime,
    string Result,
    string Temperature,
    string Humidity,
    string Pressure,
    string Calibration,
    string Item,
    string ItemFlow,
    string ItemPower,
    string ItemCurrent,
    string ItemP2,
    string ItemEfficiency,
    string ItemVacuum,
    string Value,
    string Unit,
    string Limits,
    string Judgement,
    string Pass,
    string Fail,
    string NotJudged,
    string Operator,
    string Inspector,
    string Approver,
    string Date,
    string GeneratedBy,
    string Page,
    string PageSuffix,
    string SpecNote,
    string NoNg,
    string NgPrefix,
    string UnitWatt,
    string UnitAmp,
    string UnitPercent,
    string UnitKpa,
    // ── 全开 / 全闭阶段的派生量（v3.3）──────────────────────────────
    string ItemOpenVacuum = "Open Vacuum",
    string ItemOpenP2 = "Open Inlet Power",
    string ItemOpenEta = "Open Efficiency",
    string ItemVacPower = "Closed Power",
    string ItemVacCurrent = "Closed Current",
    string ItemVacQ = "Closed Air Flow",
    string ItemVacP2 = "Closed Inlet Power",
    string ItemVacEta = "Closed Efficiency",
    // ── 美标 / 标准与供电条件（v3.5）────────────────────────────────
    string ItemAirWatts = "Air watts",
    string UnitInH2O = "inH2O",
    string UnitAirWatt = "AW",
    string Standard = "Standard",
    string Supply = "Power supply",
    string DeclaredTitle = "Declared value verification",
    string DeclaredInputPower = "Input power",
    string DeclaredSuctionPower = "Suction power",
    string DeclaredEfficiency = "Efficiency",
    string DeclaredMeasured = "Measured",
    string DeclaredValue = "Declared",
    string DeclaredAllowed = "Allowed",
    string DeclaredOk = "OK",
    string DeclaredFail = "FAIL",
    // ── 试验供电说明（本地化拼接）────────────────────────────────────
    string SupplyMaxVoltageDeviation = "max ΔV",
    string SupplyMaxFrequencyDeviation = "max Δf",
    string SupplyWithinTolerance = "within tolerance",
    string SupplyOutOfTolerance = "OUT OF TOLERANCE",
    string SupplySerialNumber = "SN",
    /// <summary>供电类型（交流）。</summary>
    string SupplyTypeAc = "AC",
    /// <summary>供电类型（直流）。</summary>
    string SupplyTypeDc = "DC",
    // ── 电池产品 / 电压范围 / 申报值判定（v3.6）──────────────────────
    string BatteryProduct = "Battery product",
    string BatteryProductYes = "Yes",
    string RatedVoltage = "Rated voltage",
    string SupplyBatterySubstitute = "PSU battery substitute",
    string DeclaredInJudgementNote = "Declared values are included in the OK/NG judgement.",
    // ── 环境数据质量与替代说明（v3.7）────────────────────────────────
    string EnvironmentData = "Environment data",
    string EnvironmentFallbackUsed = "DEFAULT VALUE USED IN CALCULATION",
    string EnvironmentRaw = "Raw",
    string EnvironmentUsed = "Used",
    string EnvironmentSensor = "Sensor",
    string EnvironmentSampledAt = "Sampled at",
    string EnvironmentMeetsRecipe = "Meets recipe requirement",
    string EnvironmentDoesNotMeetRecipe = "Does not meet recipe requirement",
    // ── 测试终态（v3.8）──────────────────────────────────────────────
    string Verdict = "Test verdict",
    string VerdictPassed = "PASSED",
    string VerdictFailed = "FAILED",
    string VerdictNotTested = "MEASUREMENT ONLY",
    string VerdictInvalid = "INVALID",
    string VerdictIncomplete = "INCOMPLETE",
    string VerdictEquipmentError = "EQUIPMENT ERROR",
    string VerdictMetricSteps = "Steps",
    string VerdictMetricJudged = "Judged",
    string VerdictMetricInvalid = "Invalid",
    string VerdictMetricMissing = "Missing",
    // ── 专业报告的步骤名称（v3.8）────────────────────────────────────
    string StepOpen = "Full open test",
    string StepEta1 = "Efficiency 1 test",
    string StepEta2 = "Efficiency 2 test",
    string StepEta3 = "Efficiency 3 test",
    string StepVac = "Vacuum test",
    string StepUnknown = "Test step")
{
    /// <summary>申报值核查行的本地化名称（报告表与结论 NG 明细共用）。</summary>
    public string DeclaredLabel(string key) => key switch
    {
        "DeclaredInputPower" => DeclaredInputPower,
        "DeclaredSuctionPower" => DeclaredSuctionPower,
        "DeclaredEfficiency" => DeclaredEfficiency,
        _ => key
    };

    /// <summary>步骤标识 → 本地化名称。专业报告的步骤分组标题使用。</summary>
    public string StepName(string step) => step switch
    {
        "Open" => StepOpen,
        "Eta1" => StepEta1,
        "Eta2" => StepEta2,
        "Eta3" => StepEta3,
        "Vac" => StepVac,
        _ => StepUnknown
    };

    /// <summary>测量项 Key → 本地化名称。与原报告表共用同一套资源。</summary>
    public string LabelForItem(string key) => key switch
    {
        "Q" or "VacQ" => ItemFlow,
        "OpenPower" or "Power" or "VacPower" => ItemPower,
        "OpenCurrent" or "Current" or "VacCurrent" => ItemCurrent,
        "P2" or "OpenP2" or "VacP2" or "InletPower" => ItemP2,
        "Eta" or "OpenEta" or "VacEta" or "InletEfficiency" => ItemEfficiency,
        "Vacuum" or "OpenVacuum" => ItemVacuum,
        "AirWatts" => ItemAirWatts,
        _ => key
    };

    public static ReportTexts Default { get; } = new(
        Title: "Product Performance Test Report",
        ReportNo: "Report No.",
        ProductInfo: "Product",
        TestConditions: "Test conditions",
        Measurements: "Measurement results",
        Conclusion: "Conclusion",
        Remarks: "Remarks",
        Signature: "Signatures",
        Sn: "Serial No.",
        Model: "Model",
        Line: "Line",
        TestTime: "Test time",
        Result: "Result",
        Temperature: "Temperature",
        Humidity: "Humidity",
        Pressure: "Atmospheric pressure",
        Calibration: "Calibration",
        Item: "Item",
        ItemFlow: "Air flow",
        ItemPower: "Input power",
        ItemCurrent: "Open current",
        ItemP2: "Suction power",
        ItemEfficiency: "Efficiency",
        ItemVacuum: "Max vacuum",
        Value: "Value",
        Unit: "Unit",
        Limits: "Limits",
        Judgement: "Judgement",
        Pass: "PASS",
        Fail: "FAIL",
        NotJudged: "—",
        Operator: "Operator",
        Inspector: "Inspector",
        Approver: "Approved by",
        Date: "Date",
        GeneratedBy: "Generated by",
        Page: "Page ",
        PageSuffix: "",
        SpecNote: "Limits are frozen from the specification snapshot taken at test time.",
        NoNg: "All items within limits.",
        NgPrefix: "Out of limits: ",
        UnitWatt: "W",
        UnitAmp: "A",
        UnitPercent: "%",
        UnitKpa: "kPa");
}
