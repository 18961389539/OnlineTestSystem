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
/// 某一核查项的最近一次结果（供界面逐项列出）。
/// 每个箱型的每个核查项各保留最新一条记录，后核查的项不会覆盖其他项。
/// </summary>
public sealed record CalibrationVerificationItemState(
    string ItemKey,
    string Label,
    string StateText,
    string DetailText,
    bool? Passed,
    bool Stale);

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

    /// <summary>每个 (箱型, 核查项) 各保留最新一条核查记录，不再只留该箱型最后一条。</summary>
    private readonly Dictionary<string, CalibrationVerificationRecord> _latestVerifications =
        new(StringComparer.OrdinalIgnoreCase);

    private static string VerificationKey(string profileKey, string itemKey)
        => string.Concat(profileKey, "\u001F", itemKey);

    public ObservableCollection<CalibrationVerificationOption> VerificationItems { get; } = new();

    /// <summary>当前箱型各核查项的最近结果（未核查的项也列出，便于看清覆盖情况）。</summary>
    public ObservableCollection<CalibrationVerificationItemState> VerificationItemStates { get; } = new();

    [ObservableProperty] private bool _hasVerificationRecords;

    [ObservableProperty] private CalibrationVerificationOption? _selectedVerificationItem;
    [ObservableProperty] private string _verifyReferenceText = string.Empty;
    [ObservableProperty] private string _verifyMeasuredText = string.Empty;
    [ObservableProperty] private string _verifyToleranceText = "5";
    [ObservableProperty] private string _verifyStandardDeviceText = string.Empty;
    [ObservableProperty] private string _latestVerificationText = string.Empty;
    [ObservableProperty] private string _verificationStateText = string.Empty;
    [ObservableProperty] private bool? _latestVerificationPassed;
    [ObservableProperty] private bool _latestVerificationStale;

    /// <summary>核查输入的行内错误提示（空串表示无错误）。</summary>
    [ObservableProperty] private string _verifyInputError = string.Empty;
    [ObservableProperty] private bool _hasVerifyInputError;

    private void SetVerifyInputError(string message)
    {
        VerifyInputError = message;
        HasVerifyInputError = message.Length > 0;
    }

    private void ClearVerifyInputErrorIfAny()
    {
        if (HasVerifyInputError) SetVerifyInputError(string.Empty);
    }

    partial void OnVerifyReferenceTextChanged(string value) => ClearVerifyInputErrorIfAny();

    partial void OnVerifyMeasuredTextChanged(string value) => ClearVerifyInputErrorIfAny();

    partial void OnVerifyToleranceTextChanged(string value) => ClearVerifyInputErrorIfAny();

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

    /// <summary>从审计日志读取两套箱型中每个核查项各自最近一次记录（最新在前）。</summary>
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
                    if (key.Length == 0) continue;
                    var record = TryParseVerificationRecord(entry.AfterJson);
                    if (record is null) continue;
                    string composite = VerificationKey(key, record.ItemKey);
                    if (!_latestVerifications.ContainsKey(composite))
                        _latestVerifications[composite] = record;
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

    /// <summary>
    /// 刷新当前箱型的核查状态：逐项取各自最近一条记录，聚合时任何一项超差都算未通过、
    /// 任何一项过期都算需重新核查；系数版本变化后旧核查自动标记为过期。
    /// </summary>
    private void UpdateLatestVerificationDisplay()
    {
        string key = TestBoxes.ProfileKey(SelectedBox);
        string currentVersion = CalibrationProfileResolver.BuildVersion(CurrentProfile);

        VerificationItemStates.Clear();
        bool anyRecord = false;
        int passed = 0;
        int failed = 0;
        int staleCount = 0;

        foreach (string itemKey in CalibrationVerificationItems.All)
        {
            if (!_latestVerifications.TryGetValue(VerificationKey(key, itemKey), out var record))
            {
                VerificationItemStates.Add(new CalibrationVerificationItemState(
                    itemKey,
                    VerificationItemLabel(itemKey),
                    Loc.T("CalVerifyStateNone", "Not verified"),
                    string.Empty,
                    null,
                    false));
                continue;
            }

            anyRecord = true;
            bool stale = !string.Equals(record.CalibrationVersion, currentVersion, StringComparison.Ordinal);
            if (record.Passed) passed++; else failed++;
            if (stale) staleCount++;

            string stateText = stale
                ? Loc.T("CalVerifyStateStale", "Re-verification required")
                : record.Passed
                    ? Loc.T("CalVerifyStatePassed", "Verified")
                    : Loc.T("CalVerifyStateFailed", "Out of tolerance");
            string detail = record.Passed
                ? Loc.F("CalVerifyItemPassLine",
                    "PASS · {0:yyyy-MM-dd HH:mm} · deviation {1:0.##}% / allowed {2:0.##}%",
                    record.VerifiedAt, record.DeviationPct, record.TolerancePct)
                : Loc.F("CalVerifyItemFailLine",
                    "FAIL · {0:yyyy-MM-dd HH:mm} · deviation {1:0.##}% / allowed {2:0.##}%",
                    record.VerifiedAt, record.DeviationPct, record.TolerancePct);
            if (stale)
                detail += Loc.T("CalVerifyStaleSuffix", " (calibration changed; re-verify required)");

            VerificationItemStates.Add(new CalibrationVerificationItemState(
                itemKey,
                VerificationItemLabel(itemKey),
                stateText,
                detail,
                record.Passed,
                stale));
        }

        HasVerificationRecords = anyRecord;
        if (!anyRecord)
        {
            LatestVerificationPassed = null;
            LatestVerificationStale = false;
            VerificationStateText = Loc.T("CalVerifyStateNone", "Not verified");
            LatestVerificationText = _auditService is null
                ? Loc.T("CalVerifyAuditUnavailable",
                    "Audit log is unavailable; verification history cannot be shown or recorded.")
                : Loc.T("CalVerifyNone", "No verification record for this box yet.");
            return;
        }

        LatestVerificationPassed = failed == 0;
        LatestVerificationStale = staleCount > 0;
        VerificationStateText = staleCount > 0
            ? Loc.T("CalVerifyStateStale", "Re-verification required")
            : failed > 0
                ? Loc.T("CalVerifyStateFailed", "Out of tolerance")
                : Loc.T("CalVerifyStatePassed", "Verified");
        string staleSuffix = staleCount > 0
            ? Loc.T("CalVerifyStaleSuffix", " (calibration changed; re-verify required)")
            : string.Empty;
        LatestVerificationText = Loc.F("CalVerifySummary",
            "{0} item(s) verified: {1} passed, {2} out of tolerance{3}.",
            passed + failed, passed, failed, staleSuffix);
    }

    /// <summary>
    /// 核查并记录：只计算偏差、判定通过/超差并写审计，不修改标定系数、不保存标定档。
    /// 超差时仅给出“进入标定”的引导文案。
    /// </summary>
    [RelayCommand]
    private async Task RecordVerificationAsync()
    {
        if (SelectedVerificationItem is null) return;

        // 核查记录挂在“已保存并生效”的标定版本上；表单有未保存修改时先拦住，
        // 避免用户以为刚改的系数已经被核查过。
        if (HasUnsavedFormChanges())
        {
            SetVerifyInputError(string.Empty);
            SetStatus(OperationStatusKind.Warning, Loc.T("MsgCalibVerifyUnsaved",
                "The form has unsaved calibration changes; the verification was not recorded. Click Confirm to save the calibration, then verify again."));
            return;
        }

        if (!TryParsePositive(VerifyReferenceText, out double reference)
            || !TryParseNonNegative(VerifyMeasuredText, out double measured)
            || !TryParsePositive(VerifyToleranceText, out double tolerance)
            || tolerance > 100)
        {
            string invalidMessage = Loc.T("MsgCalibVerifyInvalid",
                "Enter valid values: reference > 0, measured ≥ 0, and tolerance between 0 and 100%.");
            SetVerifyInputError(invalidMessage);
            SetStatus(OperationStatusKind.Warning, invalidMessage);
            return;
        }

        if (_audit is null)
        {
            string unavailableMessage = Loc.T("MsgCalibVerifyUnavailable",
                "Audit log is unavailable; the verification was not recorded.");
            SetVerifyInputError(unavailableMessage);
            SetStatus(OperationStatusKind.Warning, unavailableMessage);
            return;
        }

        CalibrationVerificationEvaluation evaluation;
        try
        {
            evaluation = CalibrationVerificationEvaluator.Evaluate(reference, measured, tolerance);
        }
        catch (ArgumentOutOfRangeException)
        {
            string invalidMessage = Loc.T("MsgCalibVerifyInvalid",
                "Enter valid values: reference > 0, measured ≥ 0, and tolerance between 0 and 100%.");
            SetVerifyInputError(invalidMessage);
            SetStatus(OperationStatusKind.Warning, invalidMessage);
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
            string failedMessage = Loc.F("MsgCalibVerifyRecordFailed", "Recording the verification failed: {0}", ex.Message);
            SetVerifyInputError(failedMessage);
            SetStatus(OperationStatusKind.Error, failedMessage);
            return;
        }

        SetVerifyInputError(string.Empty);
        _latestVerifications[VerificationKey(key, record.ItemKey)] = record;
        UpdateLatestVerificationDisplay();

        string label = VerificationItemLabel(record.ItemKey);
        if (evaluation.Passed)
        {
            SetStatus(OperationStatusKind.Success, Loc.F("MsgCalibVerifyRecordedPass",
                "Verification PASSED: {0} deviation {1:0.##}% (allowed {2:0.##}%). No calibration coefficient was changed.",
                label, evaluation.DeviationPct, tolerance));
        }
        else
        {
            SetStatus(OperationStatusKind.Error, Loc.F("MsgCalibVerifyRecordedFail",
                "Verification FAILED: {0} deviation {1:0.##}% exceeds allowed {2:0.##}%. Calibration is required: adjust and save coefficients above, then verify again.",
                label, evaluation.DeviationPct, tolerance));
        }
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
