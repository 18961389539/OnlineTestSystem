using System.Collections.ObjectModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 一条业务校验问题：文案 + 可定位的分区（可选步骤与字段名）。
/// <see cref="IsBlocking"/> 为 false 时只提示、不阻断保存（例如判定项上下限都是 0）；
/// <see cref="Field"/> 为绑定属性名，供界面点击后直达出错输入框。
/// </summary>
public sealed record ValidationIssue(
    string Message,
    string SectionKey,
    string? Step = null,
    bool IsBlocking = true,
    string? Field = null);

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
            Add(issues, Loc.T("ValModelNameRequired", "Model Name is required."), SectionKeys.ModelBasic,
                field: nameof(ModelName));

        if (!EnableOpenTest && !EnableEta1Test && !EnableEta2Test && !EnableEta3Test && !EnableVacTest)
            Add(issues, Loc.T("ValNoTestSteps", "Enable at least one test step."), SectionKeys.ModelSteps);

        // 旧版电压口径：试验电压来自系统设置里的全局电压（RATEVOLTAGE），
        // 配方级 RotateVol / 额定电压范围只是历史遗留列，不再参与校验或测试。

        // 供电相关的判定必须按「生效」的供电类型，而不是配方里的原始字段：
        // 电池产品的原始字段仍可能是交流，按原始字段判会给出「频率/电压超范围」的错误提示。
        var supplyPlan = CurrentSupplyPlan();
        bool isAcSupply = supplyPlan.SupplyType == PowerSupplyType.Ac;

        if (supplyPlan.HasConfigurationConflict)
        {
            Add(issues, Loc.T("ValBatteryNeedsDc", "Battery products must use the DC power supply type."),
                SectionKeys.ModelBasic, field: "PowerSupplyTypeIndex");
        }

        // 适用标准与试验电源参数（v3.5）；频率只在交流供电下有意义（直流/电池产品隐藏该字段）。
        if (isAcSupply)
        {
            if (!double.IsFinite(RatedFrequencyHz) || RatedFrequencyHz <= 0)
            {
                Add(issues, Loc.T("ValRatedFrequency", "Rated frequency must be greater than 0 Hz."),
                    SectionKeys.ModelBasic, field: nameof(RatedFrequencyHz));
            }
            else if (RatedFrequencyHz != 50 && RatedFrequencyHz != 60)
            {
                Add(issues, Loc.T("ValRatedFrequencyRange", "AC frequency must be 50 Hz or 60 Hz."),
                    SectionKeys.ModelBasic, field: nameof(RatedFrequencyHz));
            }
        }

        // 电压容差已从配方页移除（仅保留历史数据与自适应稳压默认阈值），不再校验以免隐藏字段阻断保存。

        double maxCurrentLimit = SupplyTypeRules.DefaultCurrentLimitA(supplyPlan.SupplyType);
        if (!double.IsFinite(CurrentLimitA) || CurrentLimitA <= 0 || CurrentLimitA > maxCurrentLimit)
        {
            Add(issues, Loc.F("ValCurrentLimit",
                    "Current limit must be greater than 0 and at most {0} A (device maximum).", maxCurrentLimit),
                SectionKeys.ModelBasic, field: nameof(CurrentLimitA));
        }

        // 孔板厚度参与国标/欧标 B 法风量系数，必须为正数。
        if (!double.IsFinite(OrificePlateThicknessMm) || OrificePlateThicknessMm <= 0)
        {
            Add(issues, Loc.T("ValOrificePlateThickness",
                    "Orifice plate thickness must be greater than 0 mm."),
                SectionKeys.ModelBasic, field: nameof(OrificePlateThicknessMm));
        }

        // 环境允许范围（v3.7）：非法范围会让引擎无法判断「实际超限」还是「传感器故障」。
        if (!double.IsFinite(EnvTempMinC) || !double.IsFinite(EnvTempMaxC)
            || EnvTempMinC >= EnvTempMaxC
            || !double.IsFinite(EnvHumidityMinRh) || !double.IsFinite(EnvHumidityMaxRh)
            || EnvHumidityMinRh < 0 || EnvHumidityMaxRh > 100 || EnvHumidityMinRh >= EnvHumidityMaxRh
            || !double.IsFinite(EnvPressureMinKpa) || !double.IsFinite(EnvPressureMaxKpa)
            || EnvPressureMinKpa <= 0 || EnvPressureMaxKpa > 200 || EnvPressureMinKpa >= EnvPressureMaxKpa)
        {
            Add(issues, Loc.T("ValEnvRange",
                    "Environment range is invalid: temperature min < max, humidity 0-100 % with min < max, pressure > 0 and at most 200 kPa with min < max."),
                SectionKeys.ModelBasic, field: nameof(EnvTempMinC));
        }

        // 复位判据：阈值必须大于 0（0 A 永远等不到复位）；连续有效时间 0 = 立即确认。
        if (!double.IsFinite(PowerOffResetCurrentA) || PowerOffResetCurrentA <= 0
            || StartCurrentHoldMs < 0 || StartCurrentHoldMs > 60_000)
        {
            string startGuardField = !double.IsFinite(PowerOffResetCurrentA) || PowerOffResetCurrentA <= 0
                ? nameof(PowerOffResetCurrentA)
                : nameof(StartCurrentHoldMs);
            Add(issues, Loc.T("ValStartGuardParameters",
                    "Reset current must be greater than 0, and hold time must be between 0 and 60000 ms."),
                SectionKeys.ModelBasic, field: startGuardField);
        }

        if (!string.IsNullOrWhiteSpace(BarcodePattern))
        {
            try
            {
                _ = new System.Text.RegularExpressions.Regex(
                    BarcodePattern,
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException)
            {
                Add(issues, Loc.T("ValBarcodePattern", "Barcode regex is invalid."), SectionKeys.ModelBasic,
                    field: nameof(BarcodePattern));
            }
        }

        // 启用 SN 比对却没填判定串会让所有扫码直接通过，属于静默放行，必须拦住保存。
        if (UseBarcode && BarcodeMatchEnabled)
        {
            string match = BarcodeMatchText?.Trim() ?? string.Empty;
            if (match.Length == 0 || match.Length > 64 || match.Any(char.IsControl))
            {
                Add(issues, Loc.T("ValBarcodeMatchText",
                        "Enter a required SN text of 1-64 printable characters."),
                    SectionKeys.ModelBasic, field: nameof(BarcodeMatchText));
            }
        }

        // 停用步骤不参与测试：旧数据里留下的 0 不该拦住保存。
        foreach (var row in StepRows.Where(r => r.IsEnabled))
        {
            if (row.Time < 1)
            {
                Add(issues, Loc.F("ValStepTime", "Step '{0}': test time must be at least 1s.", row.Label),
                    SectionKeys.ModelSteps, row.Step, field: nameof(ModelStepRow.Time));
            }

            if (row.HasHole && (!double.IsFinite(row.Hole) || row.Hole <= 0))
            {
                Add(issues, Loc.F("ValStepHole", "Step '{0}': hole diameter must be greater than 0.", row.Label),
                    SectionKeys.ModelSteps, row.Step, field: nameof(ModelStepRow.Hole));
            }

            if (row.HasInvalidRange())
            {
                Add(issues, Loc.F("ValStepLimits",
                        "Step '{0}': lower limit cannot exceed upper limit.",
                        row.Label),
                    SectionKeys.ModelSteps, row.Step, field: FirstInvalidRangeField(row));
            }

            if (row.JudgeCount == 0 && !MeasurementOnlyMode)
            {
                Add(issues, Loc.F("ValStepNoJudgeItems",
                        "Step '{0}': tick at least one judged item, otherwise the step can never fail.",
                        row.Label),
                    SectionKeys.ModelSteps, row.Step, field: nameof(ModelStepRow.JudgesPower));
            }

            // 0/0 很可能是「没填」而不是「真的要求恒为 0」：只提示、不阻断保存。
            foreach (var range in JudgedRanges(row))
            {
                if (range.Lo != 0 || range.Hi != 0) continue;
                Add(issues, Loc.F("ValStepZeroLimits",
                        "Step '{0}': '{1}' limits are 0/0. Confirm or fill them before production.",
                        row.Label,
                        range.Label),
                    SectionKeys.ModelSteps, row.Step, isBlocking: false, field: range.LoField);
            }
        }

        if (NgTime < 0)
            Add(issues, Loc.T("ValAlarmDuration", "Alarm Duration must be >= 0s."), SectionKeys.ModelOutput,
                field: nameof(NgTime));

        if (!double.IsFinite(LabelWidthMm) || LabelWidthMm is < 20 or > 150
            || !double.IsFinite(LabelHeightMm) || LabelHeightMm is < 15 or > 150)
        {
            Add(issues, Loc.T("ValLabelSize", "Label size must be 20-150 mm wide and 15-150 mm high."),
                SectionKeys.ModelOutput, field: nameof(LabelWidthMm));
        }

        // 连续稳定采样（自适应稳定）参数：与引擎 TestConfigurationValidator 同口径，非法值阻断保存。
        if (AdaptiveMinWaitMs < 0 || AdaptiveMaxWaitMs <= 0
            || AdaptiveMaxWaitMs < AdaptiveMinWaitMs || AdaptiveMaxWaitMs > 600_000)
        {
            string waitField = AdaptiveMaxWaitMs <= 0 || AdaptiveMaxWaitMs < AdaptiveMinWaitMs
                ? nameof(AdaptiveMaxWaitMs)
                : nameof(AdaptiveMinWaitMs);
            Add(issues, Loc.T("ValAdaptiveWaitRange",
                    "Adaptive stability wait must satisfy 0 <= min wait <= max wait <= 600000 ms."),
                SectionKeys.ModelSteps, field: waitField);
        }

        if (AdaptiveWindowSize is < 2 or > 200)
        {
            Add(issues, Loc.T("ValAdaptiveWindow",
                    "Stability window size must be between 2 and 200 samples."),
                SectionKeys.ModelSteps, field: nameof(AdaptiveWindowSize));
        }

        if (AdaptiveStableWindows is < 1 or > 100)
        {
            Add(issues, Loc.T("ValAdaptiveStableWindows",
                    "Consecutive stable windows must be between 1 and 100."),
                SectionKeys.ModelSteps, field: nameof(AdaptiveStableWindows));
        }

        if (!double.IsFinite(AdaptivePowerFluctuationPct)
            || AdaptivePowerFluctuationPct <= 0 || AdaptivePowerFluctuationPct > 100)
        {
            Add(issues, Loc.T("ValAdaptivePowerFluctuation",
                    "Power fluctuation threshold must be greater than 0 and at most 100%."),
                SectionKeys.ModelSteps, field: nameof(AdaptivePowerFluctuationPct));
        }

        if (!double.IsFinite(AdaptiveVacuumFluctuationPct)
            || AdaptiveVacuumFluctuationPct <= 0 || AdaptiveVacuumFluctuationPct > 100)
        {
            Add(issues, Loc.T("ValAdaptiveVacuumFluctuation",
                    "Vacuum fluctuation threshold must be greater than 0 and at most 100%."),
                SectionKeys.ModelSteps, field: nameof(AdaptiveVacuumFluctuationPct));
        }

        if (AdaptiveSamplingIntervalMs is < 1 or > 5000)
        {
            Add(issues, Loc.T("ValAdaptiveSamplingInterval",
                    "Sampling interval must be between 1 and 5000 ms."),
                SectionKeys.ModelSteps, field: nameof(AdaptiveSamplingIntervalMs));
        }

        if (!string.IsNullOrWhiteSpace(AdaptiveStabilitySteps) && !TestSteps.IsNone(AdaptiveStabilitySteps))
        {
            string? unknown = TestSteps.ParseItems(AdaptiveStabilitySteps)
                .FirstOrDefault(step => !TestSteps.All.Contains(step, StringComparer.OrdinalIgnoreCase));
            if (unknown != null)
            {
                Add(issues, Loc.F("ValAdaptiveSteps",
                        "Unknown adaptive stability step: {0}.", unknown),
                    SectionKeys.ModelSteps, field: nameof(AdaptiveStabilitySteps));
            }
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

    private static IEnumerable<(string Label, string LoField, double Lo, double Hi)> JudgedRanges(ModelStepRow row)
    {
        if (row.JudgesPower)
            yield return (Loc.T("LblPowerCol", "Power"), nameof(ModelStepRow.PowerLo), row.PowerLo, row.PowerHi);
        if (row.JudgesCurrent)
            yield return (Loc.T("LblCurrentCol", "Current"), nameof(ModelStepRow.CurLo), row.CurLo, row.CurHi);
        if (row.JudgesFlow)
            yield return (Loc.T("LblFlowCol", "Air flow"), nameof(ModelStepRow.QLo), row.QLo, row.QHi);
        if (row.JudgesVacuum)
            yield return (Loc.T("LblVacuumCol", "Vacuum"), nameof(ModelStepRow.VacLo), row.VacLo, row.VacHi);
        if (row.JudgesInletPower)
            yield return (Loc.T("LblInletPowerCol", "Inlet power"), nameof(ModelStepRow.P2Lo), row.P2Lo, row.P2Hi);
        if (row.JudgesEfficiency)
            yield return (Loc.T("LblInletEfficiencyCol", "Inlet efficiency"), nameof(ModelStepRow.EfficLo), row.EfficLo, row.EfficHi);
    }

    /// <summary>与 ModelStepRow.HasInvalidRange 同序，找到第一组非法上下限的下限字段名。</summary>
    private static string? FirstInvalidRangeField(ModelStepRow row)
    {
        if (row.JudgesPower && !ValidRange(row.PowerLo, row.PowerHi)) return nameof(ModelStepRow.PowerLo);
        if (row.JudgesCurrent && !ValidRange(row.CurLo, row.CurHi)) return nameof(ModelStepRow.CurLo);
        if (row.JudgesFlow && !ValidRange(row.QLo, row.QHi)) return nameof(ModelStepRow.QLo);
        if (row.JudgesVacuum && !ValidRange(row.VacLo, row.VacHi)) return nameof(ModelStepRow.VacLo);
        if (row.JudgesInletPower && !ValidRange(row.P2Lo, row.P2Hi)) return nameof(ModelStepRow.P2Lo);
        if (row.JudgesEfficiency && !ValidRange(row.EfficLo, row.EfficHi)) return nameof(ModelStepRow.EfficLo);
        return null;
    }

    private static bool ValidRange(double lo, double hi)
        => double.IsFinite(lo) && double.IsFinite(hi) && lo <= hi;

    private static void Add(
        List<ValidationIssue> issues,
        string message,
        string sectionKey,
        string? step = null,
        bool isBlocking = true,
        string? field = null)
        => issues.Add(new ValidationIssue(message, sectionKey, step, isBlocking, field));
}
