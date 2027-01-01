using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>标准样机比对的一行：项目、单位、参考值、本站实测值与结果。</summary>
public sealed partial class SampleComparisonRowViewModel : ObservableObject
{
    public string ItemKey { get; }

    [ObservableProperty] private string _label;
    [ObservableProperty] private string _unit;
    [ObservableProperty] private string _referenceText = string.Empty;
    [ObservableProperty] private string _measuredText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;

    public SampleComparisonRowViewModel(string itemKey, string label, string unit)
    {
        ItemKey = itemKey;
        _label = label;
        _unit = unit;
    }
}

/// <summary>
/// CalibrationViewModel 的「标准样机比对」部分：
/// 一次比对多个项目（真空度/风量/全开功率/全开电流）的参考值与本站实测值，
/// 只计算偏差并写审计，不修改任何标定系数。
/// </summary>
public sealed partial class CalibrationViewModel
{
    public ObservableCollection<SampleComparisonRowViewModel> SampleComparisonRows { get; } = new();

    [ObservableProperty] private string _sampleIdText = string.Empty;
    [ObservableProperty] private string _sampleSourceStationText = string.Empty;
    [ObservableProperty] private string _sampleToleranceText = "5";
    [ObservableProperty] private string _sampleComparisonSummary = string.Empty;
    [ObservableProperty] private bool? _sampleComparisonPassed;

    private void InitializeSampleComparisonRows()
    {
        SampleComparisonRows.Clear();
        foreach (string itemKey in CalibrationVerificationItems.All)
        {
            SampleComparisonRows.Add(new SampleComparisonRowViewModel(
                itemKey,
                VerificationItemLabel(itemKey),
                CalibrationVerificationItems.UnitFor(itemKey, SelectedBox)));
        }
    }

    private void UpdateSampleComparisonUnits()
    {
        foreach (var row in SampleComparisonRows)
            row.Unit = CalibrationVerificationItems.UnitFor(row.ItemKey, SelectedBox);
    }

    /// <summary>比对并记录：至少填一个完整项目；通过/超差都写审计，不改系数。</summary>
    [RelayCommand]
    private async Task CompareStandardSampleAsync()
    {
        if (string.IsNullOrWhiteSpace(SampleIdText))
        {
            StatusMessage = Loc.T("MsgSampleCompareNeedId", "Enter the standard sample ID before comparing.");
            return;
        }

        if (!TryParsePositive(SampleToleranceText, out double tolerance) || tolerance > 100)
        {
            StatusMessage = Loc.T("MsgSampleCompareInvalidTolerance",
                "Tolerance must be a valid number greater than 0 and at most 100%.");
            return;
        }

        if (_audit is null)
        {
            StatusMessage = Loc.T("MsgCalibVerifyUnavailable",
                "Audit log is unavailable; the verification was not recorded.");
            return;
        }

        var rows = new List<StandardSampleComparisonRow>();
        foreach (var rowVm in SampleComparisonRows)
        {
            bool referenceEmpty = string.IsNullOrWhiteSpace(rowVm.ReferenceText);
            bool measuredEmpty = string.IsNullOrWhiteSpace(rowVm.MeasuredText);
            if (referenceEmpty && measuredEmpty)
            {
                rowVm.ResultText = string.Empty;
                continue;
            }

            if (!TryParsePositive(rowVm.ReferenceText, out double reference)
                || !TryParseNonNegative(rowVm.MeasuredText, out double measured))
            {
                rowVm.ResultText = string.Empty;
                StatusMessage = Loc.F("MsgSampleCompareInvalidRow",
                    "{0}: reference must be > 0 and measured ≥ 0.", rowVm.Label);
                return;
            }

            var row = StandardSampleComparisonEvaluator.EvaluateRow(
                rowVm.ItemKey, rowVm.Unit, reference, measured, tolerance);
            rowVm.ResultText = row.Passed
                ? Loc.F("SampleCompareRowPass", "Deviation {0:0.##}% · PASS", row.DeviationPct)
                : Loc.F("SampleCompareRowFail", "Deviation {0:0.##}% · FAIL (allowed {1:0.##}%)",
                    row.DeviationPct, tolerance);
            rows.Add(row);
        }

        if (rows.Count == 0)
        {
            StatusMessage = Loc.T("MsgSampleCompareNoRows",
                "Fill at least one comparison item (reference and local measured value).");
            return;
        }

        bool passed = StandardSampleComparisonEvaluator.AllPassed(rows);
        var record = new StandardSampleComparisonRecord(
            ProfileKey: TestBoxes.ProfileKey(SelectedBox),
            Box: TestBoxes.Code(SelectedBox),
            SampleId: SampleIdText.Trim(),
            SourceStation: SampleSourceStationText?.Trim() ?? string.Empty,
            TolerancePct: tolerance,
            Rows: rows,
            Passed: passed,
            CalibrationVersion: CalibrationProfileResolver.BuildVersion(CurrentProfile),
            ComparedAt: DateTime.Now);

        string detail = string.Create(CultureInfo.InvariantCulture,
            $"sample={record.SampleId}; rows={rows.Count}; failed={rows.Count(r => !r.Passed)}; tolerance={tolerance:0.###}%; result={(passed ? "Pass" : "Fail")}");
        try
        {
            await _audit.LogAsync(
                AuditActions.StandardSampleComparison,
                record.ProfileKey,
                before: null,
                after: record,
                detail: detail);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Recording standard sample comparison failed");
            StatusMessage = Loc.F("MsgSampleCompareRecordFailed",
                "Recording the comparison failed: {0}", ex.Message);
            return;
        }

        SampleComparisonPassed = passed;
        int failed = rows.Count(r => !r.Passed);
        SampleComparisonSummary = passed
            ? Loc.F("MsgSampleCompareSummaryPass",
                "Standard sample comparison PASSED: {0} item(s), allowed deviation {1:0.##}% (sample {2}). No calibration coefficient was changed.",
                rows.Count, tolerance, record.SampleId)
            : Loc.F("MsgSampleCompareSummaryFail",
                "Standard sample comparison FAILED: {0} of {1} item(s) out of tolerance (allowed {2:0.##}%, sample {3}). No calibration coefficient was changed.",
                failed, rows.Count, tolerance, record.SampleId);
        StatusMessage = SampleComparisonSummary;
    }
}
