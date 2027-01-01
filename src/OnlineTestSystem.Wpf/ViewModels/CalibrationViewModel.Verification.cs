using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>标定核查项目选项（核查项：真空度/风量/全开功率/全开电流）。</summary>
public sealed record CalibrationVerificationOption(string Key, string Label);

/// <summary>
/// CalibrationViewModel 的「标定核查」部分：
/// 核查只按标准值/实测值算偏差并留痕，不修改任何标定系数；
/// 标定（改系数）与核查（只判定）分开，标定变更后旧核查自动视为过期。
/// </summary>
public sealed partial class CalibrationViewModel
{
    private static readonly JsonSerializerOptions VerificationJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly Dictionary<string, CalibrationVerificationRecord> _latestVerifications =
        new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<CalibrationVerificationOption> VerificationItems { get; } = new();

    [ObservableProperty] private CalibrationVerificationOption? _selectedVerificationItem;
    [ObservableProperty] private string _verifyReferenceText = string.Empty;
    [ObservableProperty] private string _verifyMeasuredText = string.Empty;
    [ObservableProperty] private string _verifyToleranceText = "5";
    [ObservableProperty] private string _verifyStandardDeviceText = string.Empty;
    [ObservableProperty] private string _latestVerificationText = string.Empty;
    [ObservableProperty] private string _verificationStateText = string.Empty;
    [ObservableProperty] private bool? _latestVerificationPassed;
    [ObservableProperty] private bool _latestVerificationStale;

    /// <summary>当前核查项在所选箱型下的显示单位（真空/风量随 B/A 箱切换）。</summary>
    public string VerifyUnitText => SelectedVerificationItem is null
        ? string.Empty
        : CalibrationVerificationItems.UnitFor(SelectedVerificationItem.Key, SelectedBox);

    partial void OnSelectedVerificationItemChanged(CalibrationVerificationOption? value)
        => OnPropertyChanged(nameof(VerifyUnitText));

    private void InitializeVerificationItems()
    {
        VerificationItems.Clear();
        VerificationItems.Add(new CalibrationVerificationOption(
            CalibrationVerificationItems.Vacuum, Loc.T("CalVerifyItemVacuum", "Vacuum")));
        VerificationItems.Add(new CalibrationVerificationOption(
            CalibrationVerificationItems.Flow, Loc.T("CalVerifyItemFlow", "Flow")));
        VerificationItems.Add(new CalibrationVerificationOption(
            CalibrationVerificationItems.OpenPower, Loc.T("CalVerifyItemPower", "Open power")));
        VerificationItems.Add(new CalibrationVerificationOption(
            CalibrationVerificationItems.OpenCurrent, Loc.T("CalVerifyItemCurrent", "Open current")));
        SelectedVerificationItem = VerificationItems[0];
    }

    /// <summary>从审计日志读取两套箱型各自最近一次核查记录（最新在前）。</summary>
    private async Task LoadVerificationHistoryAsync()
    {
        _latestVerifications.Clear();
        if (_auditService is not null)
        {
            try
            {
                var entries = await _auditService.QueryAsync(new AuditQuery(
                    Action: AuditActions.CalibrationVerification, MaxRows: 200));
                foreach (var entry in entries)
                {
                    string key = entry.Target?.Trim() ?? string.Empty;
                    if (key.Length == 0 || _latestVerifications.ContainsKey(key)) continue;
                    var record = TryParseVerificationRecord(entry.AfterJson);
                    if (record is not null) _latestVerifications[key] = record;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Loading calibration verification history failed");
            }
        }
        UpdateLatestVerificationDisplay();
    }

    /// <summary>解析审计 AfterJson 中的核查记录；字段不全或数值非法视为无效记录。</summary>
    public static CalibrationVerificationRecord? TryParseVerificationRecord(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var record = JsonSerializer.Deserialize<CalibrationVerificationRecord>(json, VerificationJsonOptions);
            if (record is null) return null;
            if (string.IsNullOrWhiteSpace(record.ProfileKey) || string.IsNullOrWhiteSpace(record.ItemKey)) return null;
            if (!double.IsFinite(record.ReferenceValue) || record.ReferenceValue <= 0) return null;
            if (!double.IsFinite(record.MeasuredValue) || record.MeasuredValue < 0) return null;
            if (!double.IsFinite(record.TolerancePct) || record.TolerancePct <= 0) return null;
            if (!double.IsFinite(record.DeviationPct) || record.DeviationPct < 0) return null;
            return record;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>刷新当前箱型的最近核查状态；系数版本变化后旧核查自动标记为需重新核查。</summary>
    private void UpdateLatestVerificationDisplay()
    {
        string key = TestBoxes.ProfileKey(SelectedBox);
        if (_latestVerifications.TryGetValue(key, out var record))
        {
            string currentVersion = CalibrationProfileResolver.BuildVersion(CurrentProfile);
            bool stale = !string.Equals(record.CalibrationVersion, currentVersion, StringComparison.Ordinal);
            LatestVerificationPassed = record.Passed;
            LatestVerificationStale = stale;
            VerificationStateText = stale
                ? Loc.T("CalVerifyStateStale", "Re-verification required")
                : record.Passed
                    ? Loc.T("CalVerifyStatePassed", "Verified")
                    : Loc.T("CalVerifyStateFailed", "Out of tolerance");

            string label = VerificationItemLabel(record.ItemKey);
            string detail = record.Passed
                ? Loc.F("CalVerifyLatestPass",
                    "Last verification: PASS · {0:yyyy-MM-dd HH:mm} · {1} deviation {2:0.##}% / allowed {3:0.##}%",
                    record.VerifiedAt, label, record.DeviationPct, record.TolerancePct)
                : Loc.F("CalVerifyLatestFail",
                    "Last verification: FAIL · {0:yyyy-MM-dd HH:mm} · {1} deviation {2:0.##}% / allowed {3:0.##}%",
                    record.VerifiedAt, label, record.DeviationPct, record.TolerancePct);
            if (stale)
                detail += Loc.T("CalVerifyStaleSuffix", " (calibration changed; re-verify required)");
            LatestVerificationText = detail;
            return;
        }

        LatestVerificationPassed = null;
        LatestVerificationStale = false;
        VerificationStateText = Loc.T("CalVerifyStateNone", "Not verified");
        LatestVerificationText = _auditService is null
            ? Loc.T("CalVerifyAuditUnavailable",
                "Audit log is unavailable; verification history cannot be shown or recorded.")
            : Loc.T("CalVerifyNone", "No verification record for this box yet.");
    }

    /// <summary>
    /// 核查并记录：只计算偏差、判定通过/超差并写审计，不修改标定系数、不保存标定档。
    /// 超差时仅给出“进入标定”的引导文案。
    /// </summary>
    [RelayCommand]
    private async Task RecordVerificationAsync()
    {
        if (SelectedVerificationItem is null) return;

        if (!TryParsePositive(VerifyReferenceText, out double reference)
            || !TryParseNonNegative(VerifyMeasuredText, out double measured)
            || !TryParsePositive(VerifyToleranceText, out double tolerance)
            || tolerance > 100)
        {
            StatusMessage = Loc.T("MsgCalibVerifyInvalid",
                "Enter valid values: reference > 0, measured ≥ 0, and tolerance between 0 and 100%.");
            return;
        }

        if (_audit is null)
        {
            StatusMessage = Loc.T("MsgCalibVerifyUnavailable",
                "Audit log is unavailable; the verification was not recorded.");
            return;
        }

        CalibrationVerificationEvaluation evaluation;
        try
        {
            evaluation = CalibrationVerificationEvaluator.Evaluate(reference, measured, tolerance);
        }
        catch (ArgumentOutOfRangeException)
        {
            StatusMessage = Loc.T("MsgCalibVerifyInvalid",
                "Enter valid values: reference > 0, measured ≥ 0, and tolerance between 0 and 100%.");
            return;
        }

        string key = TestBoxes.ProfileKey(SelectedBox);
        var record = new CalibrationVerificationRecord(
            ProfileKey: key,
            Box: TestBoxes.Code(SelectedBox),
            ItemKey: SelectedVerificationItem.Key,
            Unit: VerifyUnitText,
            ReferenceValue: reference,
            MeasuredValue: measured,
            DeviationPct: evaluation.DeviationPct,
            TolerancePct: tolerance,
            Passed: evaluation.Passed,
            StandardDevice: VerifyStandardDeviceText?.Trim() ?? string.Empty,
            CalibrationVersion: CalibrationProfileResolver.BuildVersion(CurrentProfile),
            VerifiedAt: DateTime.Now);

        string detail = string.Create(CultureInfo.InvariantCulture,
            $"item={record.ItemKey}; reference={reference:R}; measured={measured:R}; deviation={record.DeviationPct:0.###}%; tolerance={tolerance:0.###}%; result={(record.Passed ? "Pass" : "Fail")}");
        try
        {
            await _audit.LogAsync(
                AuditActions.CalibrationVerification,
                key,
                before: null,
                after: record,
                detail: detail);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Recording calibration verification failed");
            StatusMessage = Loc.F("MsgCalibVerifyRecordFailed", "Recording the verification failed: {0}", ex.Message);
            return;
        }

        _latestVerifications[key] = record;
        UpdateLatestVerificationDisplay();

        string label = VerificationItemLabel(record.ItemKey);
        StatusMessage = evaluation.Passed
            ? Loc.F("MsgCalibVerifyRecordedPass",
                "Verification PASSED: {0} deviation {1:0.##}% (allowed {2:0.##}%). No calibration coefficient was changed.",
                label, evaluation.DeviationPct, tolerance)
            : Loc.F("MsgCalibVerifyRecordedFail",
                "Verification FAILED: {0} deviation {1:0.##}% exceeds allowed {2:0.##}%. Calibration is required: adjust and save coefficients above, then verify again.",
                label, evaluation.DeviationPct, tolerance);
    }

    private static string VerificationItemLabel(string itemKey) => itemKey switch
    {
        CalibrationVerificationItems.Vacuum => Loc.T("CalVerifyItemVacuum", "Vacuum"),
        CalibrationVerificationItems.Flow => Loc.T("CalVerifyItemFlow", "Flow"),
        CalibrationVerificationItems.OpenPower => Loc.T("CalVerifyItemPower", "Open power"),
        CalibrationVerificationItems.OpenCurrent => Loc.T("CalVerifyItemCurrent", "Open current"),
        _ => itemKey
    };
}
