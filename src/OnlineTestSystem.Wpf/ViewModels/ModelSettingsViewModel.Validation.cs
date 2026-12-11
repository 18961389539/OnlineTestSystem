using System.Collections.ObjectModel;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 一条业务校验问题：文案 + 可定位的分区（可选步骤）。
/// <see cref="IsBlocking"/> 为 false 时只提示、不阻断保存（例如判定项上下限都是 0）。
/// </summary>
public sealed record ValidationIssue(
    string Message,
    string SectionKey,
    string? Step = null,
    bool IsBlocking = true);

/// <summary>
/// ModelSettingsViewModel 的实时校验部分（partial 拆分）。
/// 保存前的 ValidateModelFields 只取第一条；界面顶部的清单一次列出全部，
/// 避免用户改一条、点保存、再发现下一条。
/// </summary>
public partial class ModelSettingsViewModel
{
    public ObservableCollection<ValidationIssue> ValidationIssues { get; } = new();

    public bool HasValidationIssues => ValidationIssues.Count > 0;

    public string ValidationIssuesSummary
        => Loc.F("MsgValidationIssuesSummary", "{0} item(s) to fix", ValidationIssues.Count);

    /// <summary>全量业务校验：顺序与保存错误保持一致，便于用户预期。</summary>
    public IReadOnlyList<ValidationIssue> CollectValidationIssues()
    {
        var issues = new List<ValidationIssue>();

        if (string.IsNullOrWhiteSpace(ModelName))
            Add(issues, Loc.T("ValModelNameRequired", "Model Name is required."), SectionKeys.ModelBasic);

        if (!EnableOpenTest && !EnableEta1Test && !EnableEta2Test && !EnableEta3Test && !EnableVacTest)
            Add(issues, Loc.T("ValNoTestSteps", "Enable at least one test step."), SectionKeys.ModelSteps);

        if (!double.IsFinite(RotateVol) || RotateVol <= 0)
            Add(issues, Loc.T("ValRatedVoltage", "Rated Voltage must be greater than 0."), SectionKeys.ModelBasic);

        // 停用步骤不参与测试：旧数据里留下的 0 不该拦住保存。
        foreach (var row in StepRows.Where(r => r.IsEnabled))
        {
            if (row.Time < 1)
            {
                Add(issues, Loc.F("ValStepTime", "Step '{0}': test time must be at least 1s.", row.Label),
                    SectionKeys.ModelSteps, row.Step);
            }

            if (row.HasHole && (!double.IsFinite(row.Hole) || row.Hole <= 0))
            {
                Add(issues, Loc.F("ValStepHole", "Step '{0}': hole diameter must be greater than 0.", row.Label),
                    SectionKeys.ModelSteps, row.Step);
            }

            if (row.HasInvalidRange())
            {
                Add(issues, Loc.F("ValStepLimits",
                        "Step '{0}': lower limit cannot exceed upper limit.",
                        row.Label),
                    SectionKeys.ModelSteps, row.Step);
            }

            if (row.JudgeCount == 0)
            {
                Add(issues, Loc.F("ValStepNoJudgeItems",
                        "Step '{0}': tick at least one judged item, otherwise the step can never fail.",
                        row.Label),
                    SectionKeys.ModelSteps, row.Step);
            }

            // 0/0 很可能是「没填」而不是「真的要求恒为 0」：只提示、不阻断保存。
            foreach (var range in JudgedRanges(row))
            {
                if (range.Lo != 0 || range.Hi != 0) continue;
                Add(issues, Loc.F("ValStepZeroLimits",
                        "Step '{0}': '{1}' limits are 0/0. Confirm or fill them before production.",
                        row.Label,
                        range.Label),
                    SectionKeys.ModelSteps, row.Step, isBlocking: false);
            }
        }

        if (NgTime < 0)
            Add(issues, Loc.T("ValAlarmDuration", "Alarm Duration must be >= 0s."), SectionKeys.ModelOutput);

        if (!double.IsFinite(LabelWidthMm) || LabelWidthMm is < 20 or > 150
            || !double.IsFinite(LabelHeightMm) || LabelHeightMm is < 15 or > 150)
        {
            Add(issues, Loc.T("ValLabelSize", "Label size must be 20-150 mm wide and 15-150 mm high."),
                SectionKeys.ModelOutput);
        }

        if (!double.IsFinite(DcVoltageThreshold) || DcVoltageThreshold <= 0
            || !double.IsFinite(DcSeriesMultiplier) || DcSeriesMultiplier < 1)
        {
            Add(issues, Loc.T("ValDcSettings",
                    "DC threshold must be greater than 0 and series multiplier must be at least 1."),
                SectionKeys.ModelOutput);
        }

        if (!string.IsNullOrWhiteSpace(CalibrationProfileKey)
            && !string.Equals(CalibrationProfileKey, AutoCalibrationKey, StringComparison.OrdinalIgnoreCase)
            && CalibrationOptions.All(o =>
                !string.Equals(o.Key, CalibrationProfileKey, StringComparison.OrdinalIgnoreCase)))
        {
            Add(issues, Loc.F("ValCalibrationKey",
                    "Unknown calibration profile '{0}'. Pick Auto or one of the installed profiles.",
                    CalibrationProfileKey),
                SectionKeys.ModelBasic);
        }

        return issues;
    }

    /// <summary>刷新顶部清单；内容不变时不重建集合，避免输入时列表闪烁。</summary>
    private void RefreshValidationIssues()
    {
        var issues = CollectValidationIssues();
        if (ValidationIssues.SequenceEqual(issues)) return;

        ValidationIssues.Clear();
        foreach (var issue in issues) ValidationIssues.Add(issue);
        OnPropertyChanged(nameof(HasValidationIssues));
        OnPropertyChanged(nameof(ValidationIssuesSummary));
    }

    private static IEnumerable<(string Label, double Lo, double Hi)> JudgedRanges(ModelStepRow row)
    {
        if (row.JudgesPower)
            yield return (Loc.T("LblPowerCol", "Power"), row.PowerLo, row.PowerHi);
        if (row.JudgesCurrent)
            yield return (Loc.T("LblCurrentCol", "Current"), row.CurLo, row.CurHi);
        if (row.JudgesFlow)
            yield return (Loc.T("LblFlowCol", "Air flow"), row.QLo, row.QHi);
        if (row.JudgesVacuum)
            yield return (Loc.T("LblVacuumCol", "Vacuum"), row.VacLo, row.VacHi);
        if (row.JudgesInletPower)
            yield return (Loc.T("LblInletPowerCol", "Inlet power"), row.P2Lo, row.P2Hi);
        if (row.JudgesEfficiency)
            yield return (Loc.T("LblInletEfficiencyCol", "Inlet efficiency"), row.EfficLo, row.EfficHi);
    }

    private static void Add(
        List<ValidationIssue> issues,
        string message,
        string sectionKey,
        string? step = null,
        bool isBlocking = true)
        => issues.Add(new ValidationIssue(message, sectionKey, step, isBlocking));
}
