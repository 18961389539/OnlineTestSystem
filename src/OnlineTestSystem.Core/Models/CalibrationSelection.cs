namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 本次测试使用的标定系数与依据。随规格快照冻结，报告与追溯可解释用了哪套系数、
/// 当时的试验电压与实测电压（仅记录，不参与选档）。
/// </summary>
public sealed record CalibrationSelection(
    string ProfileKey,
    string SelectionReason,
    double ReferenceVoltage,
    double? MeasuredVoltage,
    string CalibrationVersion);

/// <summary>标定选择原因代码（写入快照，使用稳定英文标识，不随界面语言变化）。</summary>
public static class CalibrationSelectionReasons
{
    /// <summary>统一标定系数：旧版程序口径，不按电压分档选择。</summary>
    public const string SingleProfile = "SingleProfile";
}
