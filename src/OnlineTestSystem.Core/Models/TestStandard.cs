namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 配方适用的性能测试标准 / 市场。决定默认测试电压、频率、风量与真空度单位以及报表口径。
/// 老配方与老记录缺省为 CN（国标），保持升级前行为不变。
/// </summary>
public enum TestStandard
{
    CN = 0,
    EU = 1,
    US = 2
}

/// <summary>
/// 风量单位。L/s、m³/min 为公制口径（国标/欧标），CFM 为美标口径。
/// </summary>
public enum FlowUnit
{
    LiterPerSecond = 0,
    CubicMeterPerMinute = 1,
    Cfm = 2
}

/// <summary>
/// 测试供电方式：
/// Auto = 已启用且已连接的程控电源优先，否则回退 IO 继电器；
/// Programmable = 强制程控电源（未启用/未连接则拒绝开测，不静默回退）；
/// Relay = 强制走 IO 继电器（Y1 直流 / Y2 交流）。
/// </summary>
public enum SupplyMode
{
    Auto = 0,
    Programmable = 1,
    Relay = 2
}

public sealed record TestStandardInfo(
    TestStandard Standard,
    string Code,
    string MethodName,
    double DefaultVoltage,
    double DefaultFrequencyHz,
    FlowUnit DefaultFlowUnit,
    PressureUnit VacuumUnit);

/// <summary>
/// 标准口径目录：三套标准的默认试验条件集中在这里，界面与引擎共用一份，避免各写一套默认值。
/// 具体容差与条款以现行标准文本 / 工艺单为准，因此容差仍是配方可配字段。
/// </summary>
public static class TestStandardCatalog
{
    public static IReadOnlyList<TestStandardInfo> All { get; } = new[]
    {
        new TestStandardInfo(
            TestStandard.CN, "CN", "GB/T 20291.1",
            220, 50, FlowUnit.LiterPerSecond, PressureUnit.KPa),
        new TestStandardInfo(
            TestStandard.EU, "EU", "EN 60312-1 / EN IEC 62885-2",
            230, 50, FlowUnit.LiterPerSecond, PressureUnit.KPa),
        new TestStandardInfo(
            TestStandard.US, "US", "ASTM F558",
            120, 60, FlowUnit.Cfm, PressureUnit.InH2O)
    };

    public static TestStandardInfo Get(TestStandard standard)
        => All.FirstOrDefault(x => x.Standard == standard) ?? All[0];

    public static string CodeOf(TestStandard standard) => Get(standard).Code;

    /// <summary>解析标准代码；空串、未知值一律回退 CN（老数据/老配置包口径）。</summary>
    public static TestStandard Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return TestStandard.CN;
        foreach (var info in All)
        {
            if (string.Equals(info.Code, code.Trim(), StringComparison.OrdinalIgnoreCase))
                return info.Standard;
        }
        return code.Trim().ToUpperInvariant() switch
        {
            "GB" or "GB/T" => TestStandard.CN,
            "EN" or "IEC" => TestStandard.EU,
            "ASTM" or "UL" => TestStandard.US,
            _ => TestStandard.CN
        };
    }

    public static PressureUnit VacuumUnit(TestStandard standard) => Get(standard).VacuumUnit;

    public static string VacuumUnitLabel(TestStandard standard)
        => VacuumUnit(standard) == PressureUnit.InH2O ? "inH2O" : "kPa";

    /// <summary>老记录没有冻结标准字段时按 CN 解释，保证历史数据不丢、不重分组。</summary>
    public static string NormalizeCode(string? code) => Parse(code) switch
    {
        TestStandard.US => "US",
        TestStandard.EU => "EU",
        _ => "CN"
    };
}

/// <summary>
/// 风量 / 真空度 / 空气瓦特换算。内部计算与标定始终使用 SI（L/s、kPa、W），
/// 仅在记录、判定与展示层按配方单位换算，避免改动既有计算链。
/// </summary>
public static class FlowUnitConverter
{
    /// <summary>1 L/s = 0.06 m³/min。</summary>
    public const double LiterPerSecondToM3PerMin = 0.06;

    /// <summary>1 L/s = 2.11888 CFM（1 m³ = 35.3146667 ft³）。</summary>
    public const double LiterPerSecondToCfm = 2.11888;

    /// <summary>1 kPa = 4.01463 inH₂O（1 inH₂O = 0.2490889 kPa）。</summary>
    public const double KpaToInH2O = 4.01463;

    /// <summary>ASTM F558：Air Watts = CFM × inH₂O ÷ 8.5。</summary>
    public const double AirWattsDivisor = 8.5;

    public static string Label(FlowUnit unit) => unit switch
    {
        FlowUnit.Cfm => "CFM",
        FlowUnit.CubicMeterPerMinute => "m³/min",
        _ => "L/s"
    };

    public static double Convert(double value, FlowUnit from, FlowUnit to)
    {
        if (from == to) return value;
        return FromLitersPerSecond(ToLitersPerSecond(value, from), to);
    }

    public static double ToLitersPerSecond(double value, FlowUnit unit) => unit switch
    {
        FlowUnit.Cfm => value / LiterPerSecondToCfm,
        FlowUnit.CubicMeterPerMinute => value / LiterPerSecondToM3PerMin,
        _ => value
    };

    public static double FromLitersPerSecond(double litersPerSecond, FlowUnit unit) => unit switch
    {
        FlowUnit.Cfm => litersPerSecond * LiterPerSecondToCfm,
        FlowUnit.CubicMeterPerMinute => litersPerSecond * LiterPerSecondToM3PerMin,
        _ => litersPerSecond
    };

    /// <summary>把内部 kPa 真空度换算为配方/标准展示单位。</summary>
    public static double VacuumFromKpa(double kpa, PressureUnit unit)
        => unit == PressureUnit.InH2O ? kpa * KpaToInH2O : kpa;

    public static double VacuumFromKpa(double kpa, TestStandard standard)
        => VacuumFromKpa(kpa, TestStandardCatalog.VacuumUnit(standard));

    /// <summary>把任意真空度单位换算回内部 kPa。</summary>
    public static double VacuumToKpa(double value, PressureUnit unit)
        => unit == PressureUnit.InH2O ? value / KpaToInH2O : value;

    /// <summary>真空度单位换算（kPa ↔ inH₂O）。</summary>
    public static double ConvertVacuum(double value, PressureUnit from, PressureUnit to)
        => from == to ? value : VacuumFromKpa(VacuumToKpa(value, from), to);

    public static string VacuumLabel(PressureUnit unit)
        => unit == PressureUnit.InH2O ? "inH2O" : "kPa";

    /// <summary>ASTM F558 空气瓦特（输入风量 CFM、真空度 inH₂O）。</summary>
    public static double AirWatts(double flowCfm, double vacuumInH2O)
        => flowCfm * vacuumInH2O / AirWattsDivisor;
}

/// <summary>单项申报值核查结果：实测值 vs 申报值 vs 允许边界。</summary>
public sealed record DeclaredVerificationResult(
    string Key,
    double Measured,
    double Declared,
    double Allowed,
    bool Passed);

/// <summary>
/// 欧标生态设计申报值核查的统一口径：报告核查与“申报值参与判定”共用同一份计算，
/// 避免两处各算一遍导致报告显示合格、记录却判 NG（或反之）。
/// </summary>
public static class DeclaredValueVerifier
{
    public const string InputPowerKey = "DeclaredInputPower";
    public const string SuctionPowerKey = "DeclaredSuctionPower";
    public const string EfficiencyKey = "DeclaredEfficiency";
    public const double DefaultTolerancePct = 10.0;

    /// <summary>
    /// 输入功率不得高于申报值 + 容差；吸入功率/吸入效率不得低于申报值 - 容差。
    /// 申报值 ≤ 0 表示该项未配置，不生成核查行。
    /// </summary>
    public static IReadOnlyList<DeclaredVerificationResult> Verify(
        double declaredInputPowerW,
        double declaredSuctionPowerW,
        double declaredEfficiencyPct,
        double declaredTolerancePct,
        double measuredInputPowerW,
        double measuredSuctionPowerW,
        double measuredEfficiencyPct)
    {
        var rows = new List<DeclaredVerificationResult>(3);
        double tol = double.IsFinite(declaredTolerancePct) && declaredTolerancePct > 0
            ? declaredTolerancePct
            : DefaultTolerancePct;

        if (declaredInputPowerW > 0)
        {
            double allowed = declaredInputPowerW * (1 + tol / 100.0);
            rows.Add(new DeclaredVerificationResult(
                InputPowerKey, measuredInputPowerW, declaredInputPowerW, allowed,
                measuredInputPowerW <= allowed + 1e-9));
        }

        if (declaredSuctionPowerW > 0)
        {
            double allowed = declaredSuctionPowerW * (1 - tol / 100.0);
            rows.Add(new DeclaredVerificationResult(
                SuctionPowerKey, measuredSuctionPowerW, declaredSuctionPowerW, allowed,
                measuredSuctionPowerW >= allowed - 1e-9));
        }

        if (declaredEfficiencyPct > 0)
        {
            double allowed = declaredEfficiencyPct * (1 - tol / 100.0);
            rows.Add(new DeclaredVerificationResult(
                EfficiencyKey, measuredEfficiencyPct, declaredEfficiencyPct, allowed,
                measuredEfficiencyPct >= allowed - 1e-9));
        }

        return rows;
    }
}
