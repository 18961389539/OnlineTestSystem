using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的主动预警部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// </summary>
public sealed partial class QualityStatsViewModel
{
    private const int AlertMaxRows = 200;

    public ObservableCollection<QualityOption<QualityAlertStatus?>> AlertStatusOptions { get; } = new();

    [ObservableProperty] private QualityOption<QualityAlertStatus?>? _selectedAlertStatusFilter;
    [ObservableProperty] private string _alertEmptyHint = string.Empty;
    [ObservableProperty] private string _alertListNote = string.Empty;
    [ObservableProperty] private bool _hasAlertListNote;

    private QualityAlertQuery? _alertScopeQuery;
    private int _alertListVersion;
    private bool _suppressAlertStatusReload;

    /// <summary>
    /// 构建状态筛选下拉项（全部 / 待处理 / 观察中 / 已处置）；切换选项只重查列表，
    /// 概览计数（角标、页签计数）仍保持当前日期范围 + 机型的全部状态口径。
    /// </summary>
    private void RebuildAlertStatusOptions()
    {
        var current = SelectedAlertStatusFilter?.Value;
        bool previous = _suppressAlertStatusReload;
        _suppressAlertStatusReload = true;
        try
        {
            AlertStatusOptions.Clear();
            AlertStatusOptions.Add(new QualityOption<QualityAlertStatus?>(
                null, Loc.T("QaAlertFilterAll", "All statuses")));
            AlertStatusOptions.Add(new QualityOption<QualityAlertStatus?>(
                QualityAlertStatus.Open, Loc.T("QaStatusOpen", "Open")));
            AlertStatusOptions.Add(new QualityOption<QualityAlertStatus?>(
                QualityAlertStatus.Acknowledged, Loc.T("QaStatusAck", "Acknowledged")));
            AlertStatusOptions.Add(new QualityOption<QualityAlertStatus?>(
                QualityAlertStatus.Resolved, Loc.T("QaStatusResolved", "Resolved")));
            SelectedAlertStatusFilter = AlertStatusOptions.FirstOrDefault(x => x.Value == current) ?? AlertStatusOptions[0];
        }
        finally
        {
            _suppressAlertStatusReload = previous;
        }
    }

    partial void OnSelectedAlertStatusFilterChanged(QualityOption<QualityAlertStatus?>? value)
    {
        if (_suppressAlertStatusReload || _alertService == null || _alertScopeQuery == null) return;
        _ = ReloadAlertListAsync();
    }

    private async Task ReloadAlertListAsync()
    {
        var scope = _alertScopeQuery;
        if (_alertService == null || scope == null) return;

        int version = ++_alertListVersion;
        try
        {
            var listQuery = scope with { Status = SelectedAlertStatusFilter?.Value, MaxRows = AlertMaxRows };
            var alerts = await _alertService.QueryAsync(listQuery);
            if (version != _alertListVersion) return;
            ApplyAlerts(alerts, _alertSummary);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality alert list reload failed");
        }
    }

    /// <summary>刷新触发的后台预警扫描：不占住页面 busy，异常只记日志，不产生未观察任务异常。</summary>
    private async Task RunAlertScanAsync(int version, QualityQuery query, CancellationToken token)
    {
        try
        {
            await EvaluateAlertsAsync(query, notify: false, ct: token, isCurrent: () => IsCurrentRefresh(version));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality alert scan failed");
        }
    }

    /// <summary>扫描当前区间并把结果铺到界面；notify 为真时给出轻提示。</summary>
    private async Task EvaluateAlertsAsync(
        QualityQuery query,
        bool notify,
        CancellationToken ct = default,
        Func<bool>? isCurrent = null)
    {
        if (_alertService == null)
        {
            if (isCurrent?.Invoke() == false) return;
            _alertScopeQuery = null;
            _alertListVersion++;
            ApplyAlerts(Array.Empty<QualityAlert>(), new QualityAlertSummary(0, 0, 0, 0));
            return;
        }

        QualityAlertScanResult result;
        try
        {
            result = await _alertService.EvaluateAsync(query, ct: ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (isCurrent?.Invoke() == false) return;
            Log.Warning(ex, "Quality alert scan failed");
            ErrorText = Loc.F("QaAlertErrScan", "Quality alert scan failed: {0}", ex.Message);
            return;
        }

        if (isCurrent?.Invoke() == false) return;
        // 角标、页签计数、汇总文案与列表必须使用同一筛选口径（当前日期范围 + 机型），
        // 否则会出现"角标显示有预警、点进去当前范围一条都没有"；状态筛选只作用于列表。
        var scopeQuery = new QualityAlertQuery(
            From: query.From,
            To: query.To,
            ModelName: string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            MaxRows: AlertMaxRows);
        int listVersion = ++_alertListVersion;
        _alertScopeQuery = scopeQuery;
        var listQuery = scopeQuery with { Status = SelectedAlertStatusFilter?.Value };
        var alerts = await _alertService.QueryAsync(listQuery, ct);
        if (isCurrent?.Invoke() == false || listVersion != _alertListVersion) return;
        var summary = await _alertService.GetSummaryAsync(scopeQuery, ct);
        if (isCurrent?.Invoke() == false || listVersion != _alertListVersion) return;
        ApplyAlerts(alerts, summary);

        if (notify)
            UiNotifier.Info(Loc.F("QaAlertScanDone", "Scan complete: {0} new, {1} updated.", result.Created, result.Updated));
    }

    [RelayCommand]
    private async Task ScanAlertsAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            ErrorText = string.Empty;
            await EvaluateAlertsAsync(BuildQuery(), notify: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>把预警结果铺到界面集合。单独公开便于测试与语言切换时重算文案。</summary>
    public void ApplyAlerts(IReadOnlyList<QualityAlert> alerts, QualityAlertSummary summary)
        => ApplyAlertsCore(alerts, summary, reloadChart: true);

    /// <summary>
    /// 语言切换时只重建本地化文案：保留选中项、不重置正在填写的处置说明，
    /// 也不重新查询控制图（与"语言切换不重新查库"的约定一致）。
    /// </summary>
    internal void ApplyLocalizedAlerts()
        => ApplyAlertsCore(_alerts, _alertSummary, reloadChart: false);

    private void ApplyAlertsCore(IReadOnlyList<QualityAlert> alerts, QualityAlertSummary summary, bool reloadChart)
    {
        _alerts = alerts;
        _alertSummary = summary;

        int selectedId = SelectedAlert?.Id ?? 0;

        Alerts.Clear();
        foreach (var alert in alerts)
            Alerts.Add(ToAlertItem(alert));

        HasAlerts = Alerts.Count > 0;
        HasOpenAlert = summary.Open > 0;
        HasCriticalAlert = summary.OpenCritical > 0;

        bool statusFiltered = SelectedAlertStatusFilter?.Value != null;
        AlertListNote = alerts.Count >= AlertMaxRows
            ? Loc.F("QaAlertListTruncated",
                "Showing the first {0} alerts only; narrow the date range or filter by status.", AlertMaxRows)
            : string.Empty;
        HasAlertListNote = AlertListNote.Length > 0;
        AlertEmptyHint = statusFiltered && summary.Total > 0
            ? Loc.T("QaAlertNoneForFilter", "No alerts match the selected status filter.")
            : Loc.T("QaAlertEmptyHint", "Adjust the date range, or click Scan to run detection again.");

        AlertCountText = Loc.F("QaAlertCount", "{0} item(s)", Alerts.Count);
        AlertOpenCountText = summary.Open.ToString(CultureInfo.InvariantCulture);
        AlertBadgeText = Loc.F("QaAlertBadge", "{0} open alert(s)", summary.Open);
        AlertSummaryText = summary.Total == 0
            ? Loc.T("QaAlertNone", "No quality alerts detected in this range.")
            : Loc.F("QaAlertSummary", "{0} open (critical {1} / warning {2}) · {3} under watch · {4} total",
                summary.Open, summary.OpenCritical, summary.OpenWarning, summary.Acknowledged, summary.Total);

        if (!reloadChart) _suppressAlertSelectionEffects = true;
        try
        {
            SelectedAlert = selectedId > 0
                ? Alerts.FirstOrDefault(x => x.Id == selectedId) ?? Alerts.FirstOrDefault(x => x.CanAct) ?? Alerts.FirstOrDefault()
                : Alerts.FirstOrDefault(x => x.CanAct) ?? Alerts.FirstOrDefault();
        }
        finally
        {
            if (!reloadChart) _suppressAlertSelectionEffects = false;
        }

        if (!reloadChart) RefreshAlertChartLabels();
    }

    private AlertItemView ToAlertItem(QualityAlert alert)
    {
        string handledText = BuildHandledText(alert);
        return new AlertItemView
        {
            Id = alert.Id,
            ItemKey = alert.ItemKey,
            ModelName = alert.ModelName,
            KindText = KindLabel(alert.Kind),
            SeverityText = alert.Severity == QualityAlertSeverity.Critical
                ? Loc.T("QaSeverityCritical", "Critical")
                : Loc.T("QaSeverityWarning", "Warning"),
            StatusText = StatusLabel(alert.Status),
            ItemLabel = string.IsNullOrEmpty(alert.ItemKey)
                ? Loc.T("QaAlertWholeUnit", "Whole unit")
                : ItemLabel(alert.ItemKey),
            RuleText = RuleLabel(alert.RuleKey),
            DetectedText = alert.DetectedAt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
            WindowText = Loc.F("QaAlertWindow", "{0:MM-dd HH:mm} ~ {1:MM-dd HH:mm} · {2} sample(s)",
                alert.WindowStart, alert.WindowEnd, alert.SampleCount),
            WindowStart = alert.WindowStart,
            WindowEndExclusive = alert.WindowEnd < DateTime.MaxValue
                ? alert.WindowEnd.AddTicks(1)
                : alert.WindowEnd,
            DetailText = BuildAlertDetail(alert),
            DispositionText = string.IsNullOrWhiteSpace(alert.Disposition) ? string.Empty : alert.Disposition,
            HasDisposition = !string.IsNullOrWhiteSpace(alert.Disposition),
            HandledText = handledText,
            HasHandledText = !string.IsNullOrWhiteSpace(handledText),
            IsCritical = alert.Severity == QualityAlertSeverity.Critical,
            IsWarning = alert.Severity == QualityAlertSeverity.Warning,
            IsOpen = alert.Status == QualityAlertStatus.Open,
            IsAcknowledged = alert.Status == QualityAlertStatus.Acknowledged,
            IsResolved = alert.Status == QualityAlertStatus.Resolved,
            CanAct = alert.Status != QualityAlertStatus.Resolved,
            IsChartable = !string.IsNullOrEmpty(alert.ItemKey)
        };
    }

    /// <summary>确认/处置留痕（谁、何时），让操作员看到上一位处理人的记录。</summary>
    private static string BuildHandledText(QualityAlert alert)
    {
        if (alert.Status == QualityAlertStatus.Resolved && alert.ResolvedAt is { } resolvedAt)
        {
            return Loc.F("QaAlertHandledResolved", "Resolved by {0} at {1:MM-dd HH:mm}",
                string.IsNullOrWhiteSpace(alert.ResolvedBy) ? "—" : alert.ResolvedBy, resolvedAt);
        }

        if (alert.Status == QualityAlertStatus.Acknowledged && alert.AcknowledgedAt is { } ackAt)
        {
            return Loc.F("QaAlertHandledAcked", "Acknowledged by {0} at {1:MM-dd HH:mm}",
                string.IsNullOrWhiteSpace(alert.AcknowledgedBy) ? "—" : alert.AcknowledgedBy, ackAt);
        }

        if (!string.IsNullOrWhiteSpace(alert.AcknowledgedBy) && alert.AcknowledgedAt is { } anyAckAt)
        {
            return Loc.F("QaAlertHandledAcked", "Acknowledged by {0} at {1:MM-dd HH:mm}",
                alert.AcknowledgedBy, anyAckAt);
        }

        return string.Empty;
    }

    private static string BuildAlertDetail(QualityAlert alert)
    {
        if (alert.CenterLine is double cl && alert.Ucl is double ucl && alert.Lcl is double lcl)
            return Loc.F("QaAlertSpc", "CL {0:0.###} · UCL {1:0.###} · LCL {2:0.###} {3}", cl, ucl, lcl, alert.Unit);

        if (alert.Kind == QualityAlertKind.NgSpike)
            return Loc.F("QaAlertNgRun", "{0} consecutive NG unit(s)", alert.ViolationCount);

        return alert.Message;
    }

    private static string KindLabel(QualityAlertKind kind) => QualityLabels.AlertKind(kind);

    private static string RuleLabel(string ruleKey) => QualityLabels.AlertRule(ruleKey);

    private static string StatusLabel(QualityAlertStatus status) => QualityLabels.AlertStatus(status);

    private static string FormatIndex(double? value)
        => value.HasValue ? value.Value.ToString("0.00", CultureInfo.InvariantCulture) : "—";

    /// <summary>
    /// 紧凑写法：mm:ss，超过一小时用 h:mm:ss。给窄卡片用，
    /// 与 <see cref="FormatSeconds"/> 的"5 min 52 s"并存——后者给 Tooltip 与副行用。
    /// </summary>
    private static string FormatSecondsCompact(double seconds)
    {
        if (seconds <= 0) return "—";

        int total = (int)Math.Round(seconds);
        if (total < 60) return total.ToString(CultureInfo.InvariantCulture) + " " + Loc.T("QaUnitSecond", "s");

        int hours = total / 3600;
        int minutes = (total % 3600) / 60;
        int rest = total % 60;

        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{rest:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{rest:00}");
    }

    private static string FormatSeconds(double seconds)
    {
        string hourUnit = Loc.T("QaUnitHour", "h");
        string minuteUnit = Loc.T("QaUnitMinute", "min");
        string secondUnit = Loc.T("QaUnitSecond", "s");
        if (seconds <= 0) return "0.0 " + secondUnit;
        if (seconds < 60) return seconds.ToString("0.0", CultureInfo.InvariantCulture) + " " + secondUnit;

        int totalSeconds = (int)Math.Round(seconds);
        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int rest = totalSeconds % 60;

        if (hours > 0)
            return rest > 0
                ? $"{hours} {hourUnit} {minutes} {minuteUnit} {rest} {secondUnit}"
                : $"{hours} {hourUnit} {minutes} {minuteUnit}";

        return rest > 0
            ? $"{minutes} {minuteUnit} {rest} {secondUnit}"
            : $"{minutes} {minuteUnit}";
    }

    private static string ItemLabel(string key) => QualityLabels.Item(key);

    // ── 导出 ───────────────────────────────────────────────────────────────
}
