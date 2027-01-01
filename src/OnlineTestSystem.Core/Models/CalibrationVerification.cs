namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 标定核查项目：核查只验证当前标定下的测量偏差，不修改任何标定系数。
/// 键名写入审计 JSON，保持稳定英文标识。
/// </summary>
public static class CalibrationVerificationItems
{
    public const string Vacuum = "Vacuum";
    public const string Flow = "Flow";
    public const string OpenPower = "OpenPower";
    public const string OpenCurrent = "OpenCurrent";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        Vacuum, Flow, OpenPower, OpenCurrent
    };

    /// <summary>核查显示单位：B 箱为公制（kPa / L/s），A 箱为美标（inH2O / CFM）。</summary>
    public static string UnitFor(string itemKey, TestBox box) => itemKey switch
    {
        Flow => box == TestBox.A ? "CFM" : "L/s",
        Vacuum => box == TestBox.A ? "inH2O" : "kPa",
        OpenPower => "W",
        OpenCurrent => "A",
        _ => string.Empty
    };
}

/// <summary>核查判定结果：相对偏差（%）与是否在允许偏差内。</summary>
public sealed record CalibrationVerificationEvaluation(double DeviationPct, bool Passed);

/// <summary>
/// 标定核查计算：偏差 = |实测 - 标准| ÷ 标准 × 100%，不超过允许偏差即为通过。
/// 与系数反算（标准 ÷ 实测）区分开：核查只出结论，不产生系数。
/// </summary>
public static class CalibrationVerificationEvaluator
{
    public static CalibrationVerificationEvaluation Evaluate(
        double referenceValue, double measuredValue, double tolerancePct)
    {
        if (!double.IsFinite(referenceValue) || referenceValue <= 0)
            throw new ArgumentOutOfRangeException(nameof(referenceValue), "Reference value must be greater than 0.");
        if (!double.IsFinite(measuredValue) || measuredValue < 0)
            throw new ArgumentOutOfRangeException(nameof(measuredValue), "Measured value must be 0 or greater.");
        if (!double.IsFinite(tolerancePct) || tolerancePct <= 0 || tolerancePct > 100)
            throw new ArgumentOutOfRangeException(nameof(tolerancePct), "Tolerance must be in (0, 100].");

        double deviation = Math.Abs(measuredValue - referenceValue) / referenceValue * 100.0;
        return new CalibrationVerificationEvaluation(deviation, deviation <= tolerancePct + 1e-9);
    }
}

/// <summary>
/// 一次标定核查的留痕记录（写入审计 AfterJson，不修改标定档本身）。
/// <see cref="CalibrationVersion"/> 为核查时的标定版本指纹，系数变更后旧核查自动视为过期。
/// </summary>
public sealed record CalibrationVerificationRecord(
    string ProfileKey,
    string Box,
    string ItemKey,
    string Unit,
    double ReferenceValue,
    double MeasuredValue,
    double DeviationPct,
    double TolerancePct,
    bool Passed,
    string StandardDevice,
    string CalibrationVersion,
    DateTime VerifiedAt);
