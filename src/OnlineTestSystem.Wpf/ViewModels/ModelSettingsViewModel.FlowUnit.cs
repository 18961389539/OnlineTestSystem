using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的风量单位切换部分（partial 拆分）。
/// <para>
/// L/s 与 m³/min 相差约 16.67 倍。切换单位只改列头、不改数值，
/// 等于让现场按错误量级继续判定，必须显式让用户选择「换算」还是「保留原数值」。
/// </para>
/// </summary>
public partial class ModelSettingsViewModel
{
    /// <summary>1 L/s = 0.06 m³/min；反向换算除以它。</summary>
    private const double LiterPerSecToM3PerMin = 0.06;

    private bool _suppressFlowUnitConversionPrompt;

    /// <summary>单位已切换、但现有风量限值尚未换算时，显示内联提示条。</summary>
    [ObservableProperty] private bool _showFlowUnitConversionHint;

    public string FlowUnitConversionHintText => Loc.F(
        "MsgFlowUnitSwitchConvertHint",
        "Flow unit switched to {0}. Existing flow limits still use the old scale.",
        FlowUnitLabel);

    public bool HasFlowLimitsToConvert => StepRows.Any(r => r.QLo != 0 || r.QHi != 0);

    /// <summary>在 <see cref="OnUnitIsLiterPerSecChanged"/> 中调用；载入配方时静默。</summary>
    private void EvaluateFlowUnitConversion()
    {
        if (_isLoading || _suppressFlowUnitConversionPrompt)
        {
            ShowFlowUnitConversionHint = false;
            return;
        }

        ShowFlowUnitConversionHint = HasFlowLimitsToConvert;
    }

    /// <summary>
    /// 按当前单位反向换算所有非零风量限值。
    /// 停用/未判定行的数值也会落库、也可能被报告读取，所以一并换算，
    /// 避免这些隐藏数据仍停留在旧量级。
    /// </summary>
    [RelayCommand]
    private void ConvertFlowLimits()
    {
        double factor = UnitIsLiterPerSec
            ? 1 / LiterPerSecToM3PerMin
            : LiterPerSecToM3PerMin;

        int converted = 0;
        _suppressFlowUnitConversionPrompt = true;
        try
        {
            foreach (var row in StepRows)
            {
                if (row.QLo == 0 && row.QHi == 0) continue;
                row.QLo = RoundFlow(row.QLo * factor);
                row.QHi = RoundFlow(row.QHi * factor);
                converted++;
            }
        }
        finally
        {
            _suppressFlowUnitConversionPrompt = false;
        }

        ShowFlowUnitConversionHint = false;
        if (converted > 0) SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgFlowLimitsConverted",
            "Converted flow limits in {0} step(s) to {1}.",
            converted,
            FlowUnitLabel));
    }

    /// <summary>保留原有数值，但明确告知：从现在起这些数字按新单位解释。</summary>
    [RelayCommand]
    private void KeepFlowLimits()
    {
        ShowFlowUnitConversionHint = false;
        SetStatusNotice(Loc.T(
            "MsgFlowLimitsKept",
            "Flow limits were kept unchanged; they now use the new unit."));
    }

    /// <summary>保留 2 位小数，避免浮点长尾（例如 16.6667 变成 1.000002）。</summary>
    private static double RoundFlow(double value)
        => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
