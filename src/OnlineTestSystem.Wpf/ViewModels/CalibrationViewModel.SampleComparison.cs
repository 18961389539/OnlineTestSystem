using System.Collections.ObjectModel;
using System.ComponentModel;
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

    /// <summary>本行最近一次比对是否通过；null 表示尚未比对或输入已变更。</summary>
    [ObservableProperty] private bool? _passed;

    /// <summary>本行输入非法时的行内错误提示。</summary>
    [ObservableProperty] private string _errorText = string.Empty;
    [ObservableProperty] private bool _hasError;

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

    /// <summary>样机比对顶部字段（编号/允许偏差/审计/至少一项）的行内错误提示。</summary>
    [ObservableProperty] private string _sampleComparisonInputError = string.Empty;
    [ObservableProperty] private bool _hasSampleComparisonInputError;

    private void SetSampleComparisonInputError(string message)
    {
        SampleComparisonInputError = message;
        HasSampleComparisonInputError = message.Length > 0;
    }

    private static void SetRowError(SampleComparisonRowViewModel row, string message)
    {
        row.ErrorText = message;
        row.HasError = message.Length > 0;
    }

    private void ClearSampleComparisonErrors()
    {
        SetSampleComparisonInputError(string.Empty);
        foreach (var row in SampleComparisonRows)
        {
            if (row.HasError) SetRowError(row, string.Empty);
        }
    }

    private void InitializeSampleComparisonRows()
    {
        SampleComparisonRows.Clear();
        foreach (string itemKey in CalibrationVerificationItems.All)
        {
            var row = new SampleComparisonRowViewModel(
                itemKey,
                VerificationItemLabel(itemKey),
                CalibrationVerificationItems.UnitFor(itemKey, SelectedBox));
            row.PropertyChanged += OnSampleComparisonRowChanged;
            SampleComparisonRows.Add(row);
        }
    }

    private void UpdateSampleComparisonUnits()
    {
        foreach (var row in SampleComparisonRows)
            row.Unit = CalibrationVerificationItems.UnitFor(row.ItemKey, SelectedBox);
    }

    /// <summary>输入一改，旧的通过/超差结论立即失效：结果必须与当前输入一一对应。</summary>
    private void OnSampleComparisonRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SampleComparisonRowViewModel.ReferenceText)
            or nameof(SampleComparisonRowViewModel.MeasuredText)))
            return;

        if (sender is SampleComparisonRowViewModel row)
        {
            if (row.ResultText.Length > 0) row.ResultText = string.Empty;
            if (row.Passed is not null) row.Passed = null;
            if (row.HasError) SetRowError(row, string.Empty);
        }
        SampleComparisonSummary = string.Empty;
        SampleComparisonPassed = null;
        if (HasSampleComparisonInputError) SetSampleComparisonInputError(string.Empty);
    }

    partial void OnSampleIdTextChanged(string value) => InvalidateSampleComparisonResults();

    partial void OnSampleToleranceTextChanged(string value) => InvalidateSampleComparisonResults();

    private void InvalidateSampleComparisonResults()
    {
        foreach (var row in SampleComparisonRows)
        {
            if (row.ResultText.Length > 0) row.ResultText = string.Empty;
            if (row.Passed is not null) row.Passed = null;
        }
        SampleComparisonSummary = string.Empty;
        SampleComparisonPassed = null;
        ClearSampleComparisonErrors();
    }

    /// <summary>清空标准样机比对的输入与结果（切换箱型/重新载入/导入后单位或系数已变）。</summary>
    private void ResetSampleComparison(bool keepIdentity)
    {
        foreach (var row in SampleComparisonRows)
        {
            row.ReferenceText = string.Empty;
            row.MeasuredText = string.Empty;
            row.ResultText = string.Empty;
            row.Passed = null;
            SetRowError(row, string.Empty);
        }
        SampleComparisonSummary = string.Empty;
        SampleComparisonPassed = null;
        SetSampleComparisonInputError(string.Empty);
        if (!keepIdentity)
        {
            SampleIdText = string.Empty;
            SampleSourceStationText = string.Empty;
            SampleToleranceText = "5";
        }
    }

    /// <summary>比对并记录：至少填一个完整项目；通过/超差都写审计，不改系数。</summary>
    [RelayCommand]
    private async Task CompareStandardSampleAsync()
    {
        ClearSampleComparisonErrors();

        // 比对记录同样挂在“已保存并生效”的标定版本上；表单脏时不记录，避免误以为新系数已被比对。
        if (HasUnsavedFormChanges())
        {
            string dirtyMessage = Loc.T("MsgSampleCompareUnsaved",
                "The form has unsaved calibration changes; the comparison was not recorded. Click Confirm to save the calibration, then compare again.");
            SetSampleComparisonInputError(dirtyMessage);
            SetStatus(OperationStatusKind.Warning, dirtyMessage);
            return;
        }

        if (string.IsNullOrWhiteSpace(SampleIdText))
        {
            string needIdMessage = Loc.T("MsgSampleCompareNeedId", "Enter the standard sample ID before comparing.");
            SetSampleComparisonInputError(needIdMessage);
            SetStatus(OperationStatusKind.Warning, needIdMessage);
            return;
        }

        if (!TryParsePositive(SampleToleranceText, out double tolerance) || tolerance > 100)
        {
            string toleranceMessage = Loc.T("MsgSampleCompareInvalidTolerance",
                "Tolerance must be a valid number greater than 0 and at most 100%.");
            SetSampleComparisonInputError(toleranceMessage);
            SetStatus(OperationStatusKind.Warning, toleranceMessage);
            return;
        }

        if (_audit is null)
        {
            string unavailableMessage = Loc.T("MsgCalibVerifyUnavailable",
                "Audit log is unavailable; the verification was not recorded.");
            SetSampleComparisonInputError(unavailableMessage);
            SetStatus(OperationStatusKind.Warning, unavailableMessage);
            return;
        }

        // 先全部校验并算完，再一次性写回行结果：中途发现非法输入时不留下半套“通过”标记。
        var evaluated = new List<(SampleComparisonRowViewModel RowVm, StandardSampleComparisonRow Row)>();
        foreach (var rowVm in SampleComparisonRows)
        {
            bool referenceEmpty = string.IsNullOrWhiteSpace(rowVm.ReferenceText);
            bool measuredEmpty = string.IsNullOrWhiteSpace(rowVm.MeasuredText);
            if (referenceEmpty && measuredEmpty) continue;

            if (!TryParsePositive(rowVm.ReferenceText, out double reference)
                || !TryParseNonNegative(rowVm.MeasuredText, out double measured))
            {
                string rowMessage = Loc.F("MsgSampleCompareInvalidRow",
                    "{0}: reference must be > 0 and measured ≥ 0.", rowVm.Label);
                SetRowError(rowVm, rowMessage);
                SetStatus(OperationStatusKind.Warning, rowMessage);
                return;
            }

            var row = StandardSampleComparisonEvaluator.EvaluateRow(
                rowVm.ItemKey, rowVm.Unit, reference, measured, tolerance);
            evaluated.Add((rowVm, row));
        }

        if (evaluated.Count == 0)
        {
            string noRowsMessage = Loc.T("MsgSampleCompareNoRows",
                "Fill at least one comparison item (reference and local measured value).");
            SetSampleComparisonInputError(noRowsMessage);
            SetStatus(OperationStatusKind.Warning, noRowsMessage);
            return;
        }

        var evaluatedByRow = evaluated.ToDictionary(x => x.RowVm, x => x.Row);
        foreach (var rowVm in SampleComparisonRows)
        {
            if (!evaluatedByRow.TryGetValue(rowVm, out var row))
            {
                rowVm.ResultText = string.Empty;
                rowVm.Passed = null;
                continue;
            }
            rowVm.Passed = row.Passed;
            rowVm.ResultText = row.Passed
                ? Loc.F("SampleCompareRowPass", "Deviation {0:0.##}% · PASS", row.DeviationPct)
                : Loc.F("SampleCompareRowFail", "Deviation {0:0.##}% · FAIL (allowed {1:0.##}%)",
                    row.DeviationPct, tolerance);
        }

        var rows = evaluated.Select(x => x.Row).ToList();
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
            string failedMessage = Loc.F("MsgSampleCompareRecordFailed",
                "Recording the comparison failed: {0}", ex.Message);
            SetSampleComparisonInputError(failedMessage);
            SetStatus(OperationStatusKind.Error, failedMessage);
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
        SetStatus(passed ? OperationStatusKind.Success : OperationStatusKind.Error, SampleComparisonSummary);
    }
}
