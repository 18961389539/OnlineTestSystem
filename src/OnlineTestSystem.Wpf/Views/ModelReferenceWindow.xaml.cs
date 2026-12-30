using System.Globalization;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>参考面板的一行：勾选后按 ±3σ 或 Min~Max 填入编辑区。</summary>
public sealed partial class ReferenceStatRow : ObservableObject
{
    [ObservableProperty] private bool _isSelected;

    public required string StepLabel { get; init; }
    public required string ItemLabel { get; init; }
    public required string Count { get; init; }
    public required string Min { get; init; }
    public required string Mean { get; init; }
    public required string Max { get; init; }
    public required ReferenceStat Stat { get; init; }
}

public partial class ModelReferenceWindow : Window
{
    private readonly List<ReferenceStatRow> _rows = new();
    private readonly Func<IReadOnlyCollection<ReferenceFill>, int> _apply;

    public ModelReferenceWindow(
        string modelName,
        ModelReferenceReport report,
        Func<IReadOnlyCollection<ReferenceFill>, int> apply)
    {
        InitializeComponent();
        _apply = apply;

        Title = Loc.F("TitleReference", "Measured reference - {0}", modelName);
        TxtTitle.Text = Title;

        var flowUnit = report.FlowUnit
            ?? (report.UnitIsLiterPerSec ? FlowUnit.LiterPerSecond : FlowUnit.CubicMeterPerMinute);
        var vacuumUnit = report.VacuumUnit ?? PressureUnit.KPa;
        string unit = FlowUnitConverter.Label(flowUnit);
        TxtSummary.Text = report.SampleCount == 0
            ? Loc.T("MsgReferenceNoData", "No test records found for this recipe yet.")
            : Loc.F(
                "MsgReferenceSummary",
                "Last {0} record(s), {1:yyyy-MM-dd} to {2:yyyy-MM-dd}; flow unit: {3}.",
                report.SampleCount,
                report.Oldest ?? DateTime.MinValue,
                report.Newest ?? DateTime.MinValue,
                unit);

        foreach (var stat in report.Stats)
        {
            _rows.Add(new ReferenceStatRow
            {
                StepLabel = StepLabel(stat.Step),
                ItemLabel = ItemLabel(stat.Item, flowUnit, vacuumUnit),
                Count = stat.Count.ToString(CultureInfo.CurrentCulture),
                Min = N(stat.Min),
                Mean = N(stat.Mean),
                Max = N(stat.Max),
                Stat = stat
            });
        }

        StatList.ItemsSource = _rows;
    }

    private void OnFillSigmaClick(object sender, RoutedEventArgs e) => Fill(useSigma: true);

    private void OnFillMinMaxClick(object sender, RoutedEventArgs e) => Fill(useSigma: false);

    private void Fill(bool useSigma)
    {
        var selected = _rows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            UiNotifier.Warning(Loc.T("MsgReferenceSelectItems", "Select at least one reference item first."));
            return;
        }

        var fills = selected.Select(r => BuildFill(r.Stat, useSigma)).ToList();
        if (_apply(fills) > 0) DialogResult = true;
    }

    private static ReferenceFill BuildFill(ReferenceStat stat, bool useSigma)
    {
        double lo;
        double hi;

        if (useSigma && stat.StdDev > 1e-9)
        {
            lo = stat.Mean - 3 * stat.StdDev;
            hi = stat.Mean + 3 * stat.StdDev;
        }
        else
        {
            double span = (stat.Max - stat.Min) * 0.05;
            lo = stat.Min - span;
            hi = stat.Max + span;
        }

        if (Math.Abs(hi - lo) < 1e-9)
        {
            double pad = Math.Max(0.01, Math.Abs(stat.Mean) * 0.05);
            lo -= pad;
            hi += pad;
        }

        lo = Math.Max(0, lo);
        return new ReferenceFill(stat.Step, stat.Item, Round(lo), Round(hi));
    }

    private static double Round(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _)) DialogResult = false;
    }

    private static string N(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    private static string StepLabel(string step) => step switch
    {
        TestSteps.Open => Loc.T("ChkFullOpenTest", "Full Open Test"),
        TestSteps.Eta1 => Loc.T("ChkEffTest1", "Efficiency Test 1"),
        TestSteps.Eta2 => Loc.T("ChkEffTest2", "Efficiency Test 2"),
        TestSteps.Eta3 => Loc.T("ChkEffTest3", "Efficiency Test 3"),
        _ => Loc.T("ChkFullClosedVac", "Full Closed Test")
    };

    private static string ItemLabel(string item, FlowUnit flowUnit, PressureUnit vacuumUnit) => item switch
    {
        JudgeItemKeys.Power => Loc.T("LblPowerCol", "Power"),
        JudgeItemKeys.Current => Loc.T("LblCurrentCol", "Current"),
        JudgeItemKeys.Flow => $"{Loc.T("LblFlowCol", "Air flow")} ({FlowUnitConverter.Label(flowUnit)})",
        JudgeItemKeys.Vacuum => $"{Loc.T("LblVacuumCol", "Vacuum")} ({FlowUnitConverter.VacuumLabel(vacuumUnit)})",
        JudgeItemKeys.InletPower => Loc.T("LblInletPowerCol", "Inlet power"),
        JudgeItemKeys.InletEfficiency => Loc.T("LblInletEfficiencyCol", "Inlet efficiency"),
        _ => item
    };
}
