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

        if (!double.IsFinite(RotateVol) || RotateVol <= 0)
            Add(issues, Loc.T("ValRatedVoltage", "Rated Voltage must be greater than 0."), SectionKeys.ModelBasic,
                field: nameof(RotateVol));

        // v3.6 额定电压范围：两项都填 0 表示按单值额定电压；否则必须成对有效且下限不大于上限
        bool hasAnyVoltageRangeBound = RatedVoltageMin != 0 || RatedVoltageMax != 0;
        if (!double.IsFinite(RatedVoltageMin) || !double.IsFinite(RatedVoltageMax)
            || RatedVoltageMin < 0 || RatedVoltageMax < 0
            || (hasAnyVoltageRangeBound && !(RatedVoltageMin > 0 && RatedVoltageMax >= RatedVoltageMin)))
        {
            Add(issues, Loc.T("ValVoltageRange", "Rated voltage range requires both bounds > 0 and min <= max."),
                SectionKeys.ModelBasic, field: nameof(RatedVoltageMin));
        }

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

        if (!double.IsFinite(VoltageTolerancePct) || VoltageTolerancePct < 0)
            Add(issues, Loc.T("ValVoltageTolerance", "Voltage tolerance must not be negative."),
                SectionKeys.ModelBasic, field: nameof(VoltageTolerancePct));

        // 交流电源上限按额定电压范围的上限判；未配置范围时按单值试验电压判。
        bool hasVoltageRange = RatedVoltageMin > 0 && RatedVoltageMax >= RatedVoltageMin;
        double maxAcVoltage = hasVoltageRange ? RatedVoltageMax : RotateVol;
        if (isAcSupply && maxAcVoltage > 300)
            Add(issues, Loc.T("ValAcVoltageRange", "AC power source voltage must not exceed 300 V."),
                SectionKeys.ModelBasic, field: hasVoltageRange ? nameof(RatedVoltageMax) : nameof(RotateVol));

        if (!double.IsFinite(DeclaredInputPowerW) || DeclaredInputPowerW < 0
            || !double.IsFinite(DeclaredSuctionPowerW) || DeclaredSuctionPowerW < 0
            || !double.IsFinite(DeclaredEfficiencyPct) || DeclaredEfficiencyPct < 0)
        {
            Add(issues, Loc.T("ValDeclaredValues", "Declared values must not be negative."),
                SectionKeys.ModelBasic, field: nameof(DeclaredInputPowerW));
        }

        if (!double.IsFinite(DeclaredVerificationTolerancePct)
            || DeclaredVerificationTolerancePct <= 0 || DeclaredVerificationTolerancePct > 100)
        {
            Add(issues, Loc.T("ValDeclaredTolerance", "Declared verification tolerance must be greater than 0 and at most 100 %."),
                SectionKeys.ModelBasic, field: nameof(DeclaredVerificationTolerancePct));
        }

        // 终态前置条件（v3.8）：仅测量模式不能与申报值判定并存。
        if (MeasurementOnlyMode && DeclaredValuesParticipateInJudgement)
        {
            Add(issues, Loc.T("ValMeasurementOnlyDeclared",
                    "Measurement-only mode cannot participate in declared-value judgement."),
                SectionKeys.ModelBasic, field: nameof(MeasurementOnlyMode));
        }
        if (DeclaredValuesParticipateInJudgement)
        {
            if (DeclaredInputPowerW > 0 && !EnableOpenTest)
                Add(issues, Loc.T("ValDeclaredNeedsOpen",
                        "Declared input power verification requires the Open step."),
                    SectionKeys.ModelSteps, TestSteps.Open, field: "IsEnabled");
            if ((DeclaredSuctionPowerW > 0 || DeclaredEfficiencyPct > 0)
                && !(EnableEta1Test || EnableEta2Test || EnableEta3Test))
                Add(issues, Loc.T("ValDeclaredNeedsEfficiency",
                        "Declared suction power/efficiency verification requires an efficiency step."),
                    SectionKeys.ModelSteps, TestSteps.Eta1, field: "IsEnabled");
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

        if (!string.IsNullOrWhiteSpace(CalibrationProfileKey)
            && !string.Equals(CalibrationProfileKey, AutoCalibrationKey, StringComparison.OrdinalIgnoreCase)
            && CalibrationOptions.All(o =>
                !string.Equals(o.Key, CalibrationProfileKey, StringComparison.OrdinalIgnoreCase)))
        {
            Add(issues, Loc.F("ValCalibrationKey",
                    "Unknown calibration profile '{0}'. Pick Auto or one of the installed profiles.",
                    CalibrationProfileKey),
                SectionKeys.ModelBasic, field: nameof(CalibrationProfileKey));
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
