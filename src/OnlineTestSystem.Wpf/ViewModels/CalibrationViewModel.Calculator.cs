using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>标准值反算系数的目标参数选项。</summary>
public sealed record CalibrationCalcTarget(string Key, string Label);

/// <summary>
/// CalibrationViewModel 的「标准值反算系数」部分：
/// 系数 = 标准表读数 ÷ 实测读数，结果只填入表单，仍由「确认」统一保存并记审计。
/// </summary>
public sealed partial class CalibrationViewModel
{
    public const string HoleFactorCalcKey = "HoleFactor";

    /// <summary>反算系数统一保留的小数位：与状态提示的 0.#### 一致，避免表单里出现一长串浮点尾数。</summary>
    public const int FactorDecimals = 4;

    public ObservableCollection<CalibrationCalcTarget> CalcTargets { get; } = new();

    [ObservableProperty] private CalibrationCalcTarget? _selectedCalcTarget;
    [ObservableProperty] private string _calcStandardText = string.Empty;
    [ObservableProperty] private string _calcMeasuredText = string.Empty;
    [ObservableProperty] private string _calcHoleSizeText = "50";

    /// <summary>目标为按孔径系数时才需要填“目标孔径”。</summary>
    public bool IsCalcHoleTarget => SelectedCalcTarget?.Key == HoleFactorCalcKey;

    partial void OnSelectedCalcTargetChanged(CalibrationCalcTarget? value)
        => OnPropertyChanged(nameof(IsCalcHoleTarget));

    private void InitializeCalcTargets()
    {
        CalcTargets.Clear();
        CalcTargets.Add(new CalibrationCalcTarget(HoleFactorCalcKey,
            Loc.T("CalCalcTargetHoleFactor", "Per-hole vacuum factor")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(StandardVoltage),
            Loc.T("LblStandardVoltage", "Standard Voltage")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KOpenQ),
            Loc.T("LblCoeffFullOpenFlow", "Full Open Flow")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KOpenPow),
            Loc.T("LblCoeffFullOpenPower", "Full Open Power")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KOpenCur),
            Loc.T("LblCoeffFullOpenCurrent", "Full Open Current")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KShutH),
            Loc.T("LblVacuum", "Full Closed Vacuum")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KP2),
            Loc.T("LblInletPower", "Inlet Power")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KEta),
            Loc.T("LblCoeffEfficiency", "Efficiency")));
        CalcTargets.Add(new CalibrationCalcTarget(nameof(KRpm),
            Loc.T("LblCoeffRpm", "RPM")));
        SelectedCalcTarget = CalcTargets[0];
    }

    /// <summary>按 标准值 ÷ 实测值 计算并填入所选目标；非法输入只提示、不改任何字段。</summary>
    [RelayCommand]
    private void ApplyCalculatedFactor()
    {
        if (SelectedCalcTarget is null) return;

        if (!TryParsePositive(CalcStandardText, out double reference)
            || !TryParsePositive(CalcMeasuredText, out double measured))
        {
            SetStatus(OperationStatusKind.Warning, Loc.T("CalCalcInvalid",
                "Standard and measured values must be positive numbers."));
            return;
        }

        double factor = Math.Round(reference / measured, FactorDecimals, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(factor) || factor <= 0)
        {
            SetStatus(OperationStatusKind.Warning, Loc.T("CalCalcInvalid",
                "Standard and measured values must be positive numbers."));
            return;
        }

        string key = SelectedCalcTarget.Key;
        if (key == HoleFactorCalcKey)
        {
            if (!TryParseNonNegative(CalcHoleSizeText, out double holeSize))
            {
                SetStatus(OperationStatusKind.Warning, Loc.T("CalCalcHoleInvalid",
                    "Target hole size must be a valid number greater than or equal to 0."));
                return;
            }
            SetHoleFactorFromCalculator(holeSize, factor);
        }
        else
        {
            SetScalarFactorFromCalculator(key, factor);
        }

        SetStatus(OperationStatusKind.Info, Loc.F("CalCalcApplied",
            "Updated {0} = {1:0.####} (unsaved; click Confirm to apply).",
            SelectedCalcTarget.Label, factor));
    }

    private void SetScalarFactorFromCalculator(string key, double factor)
    {
        switch (key)
        {
            case nameof(StandardVoltage): StandardVoltage = factor; break;
            case nameof(KShutH): KShutH = factor; break;
            case nameof(KOpenQ): KOpenQ = factor; break;
            case nameof(KOpenPow): KOpenPow = factor; break;
            case nameof(KOpenCur): KOpenCur = factor; break;
            case nameof(KP2): KP2 = factor; break;
            case nameof(KEta): KEta = factor; break;
            case nameof(KRpm): KRpm = factor; break;
        }
    }

    private void SetHoleFactorFromCalculator(double holeSizeMm, double factor)
    {
        double normalized = Math.Round(holeSizeMm, 6);
        var row = HoleFactors.FirstOrDefault(r =>
            Math.Abs(r.HoleSizeMm - normalized) <= CalibrationHoleFactors.HoleToleranceMm);
        if (row is null)
        {
            // 目标孔径尚未配置时直接新增一行，省去“先加孔再填系数”的两步操作。
            row = new CalibrationHoleFactorRow { HoleSizeMm = normalized, Factor = factor };
            row.PropertyChanged += OnHoleFactorRowChanged;
            HoleFactors.Add(row);
            OnPropertyChanged(nameof(HasHoleFactors));
        }
        else
        {
            row.Factor = factor;
        }
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    private static bool TryParsePositive(string? text, out double value)
        => TryParseNumber(text, out value) && value > 0;

    private static bool TryParseNonNegative(string? text, out double value)
        => TryParseNumber(text, out value) && value >= 0;

    private static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        return (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
               && double.IsFinite(value);
    }
}
