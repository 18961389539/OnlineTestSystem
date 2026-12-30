namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 本次测试选用的标定档与选择依据。随规格快照冻结，报告与追溯可解释
/// 「为什么用了这套系数」以及供电稳定后的实测电压。
/// </summary>
public sealed record CalibrationSelection(
    string ProfileKey,
    string SelectionReason,
    double ReferenceVoltage,
    double? MeasuredVoltage,
    string CalibrationVersion);

/// <summary>标定档选择原因代码（写入快照，使用稳定英文标识，不随界面语言变化）。</summary>
public static class CalibrationSelectionReasons
{
    /// <summary>配方显式绑定了标定档。</summary>
    public const string ExplicitBinding = "ExplicitBinding";

    /// <summary>程控交流供电：按配方试验电压选档，稳定后校验实测电压。</summary>
    public const string ProgrammableAcRecipeVoltage = "ProgrammableAcRecipeVoltage";

    /// <summary>程控直流供电：按配方直流试验电压选档，稳定后校验实测电压。</summary>
    public const string ProgrammableDcRecipeVoltage = "ProgrammableDcRecipeVoltage";

    /// <summary>继电器/外部供电：没有程控设定值，按稳定后的实测电压选档。</summary>
    public const string ExternalMeasuredVoltage = "ExternalMeasuredVoltage";
}
