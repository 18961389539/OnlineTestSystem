namespace OnlineTestSystem.Core.Models;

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
    JudgementStatus Status);

/// <summary>报告中的一行测量项。Lo/Hi 为空表示该记录没有可用的限值（旧数据且机型已删除）。</summary>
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
    bool LimitsFromSnapshot,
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
    bool DeclaredInJudgement = false)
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
    string LegacySpecNote,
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
    // ── 试验供电说明（v3.5 本地化拼接）──────────────────────────────
    string SupplyRelay = "relay",
    string SupplyMaxVoltageDeviation = "max ΔV",
    string SupplyMaxFrequencyDeviation = "max Δf",
    string SupplyWithinTolerance = "within tolerance",
    string SupplyOutOfTolerance = "OUT OF TOLERANCE",
    string SupplySerialNumber = "SN",
    // ── 电池产品 / 电压范围 / 申报值判定（v3.6）──────────────────────
    string BatteryProduct = "Battery product",
    string BatteryProductYes = "Yes",
    string RatedVoltage = "Rated voltage",
    string SupplyBatterySubstitute = "PSU battery substitute",
    string DeclaredInJudgementNote = "Declared values are included in the OK/NG judgement.")
{
    /// <summary>申报值核查行的本地化名称（报告表与结论 NG 明细共用）。</summary>
    public string DeclaredLabel(string key) => key switch
    {
        "DeclaredInputPower" => DeclaredInputPower,
        "DeclaredSuctionPower" => DeclaredSuctionPower,
        "DeclaredEfficiency" => DeclaredEfficiency,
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
        LegacySpecNote: "No specification snapshot for this record; limits fall back to the current model settings.",
        NoNg: "All items within limits.",
        NgPrefix: "Out of limits: ",
        UnitWatt: "W",
        UnitAmp: "A",
        UnitPercent: "%",
        UnitKpa: "kPa");
}
