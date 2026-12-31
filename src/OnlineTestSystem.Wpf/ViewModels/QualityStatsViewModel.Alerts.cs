using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的主动预警部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// </summary>
public sealed partial class QualityStatsViewModel
{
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
        var alerts = await _alertService.QueryAsync(new QualityAlertQuery(
            From: query.From,
            To: query.To,
            ModelName: string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            MaxRows: 200), ct);
        if (isCurrent?.Invoke() == false) return;
        var summary = await _alertService.GetSummaryAsync(ct);
        if (isCurrent?.Invoke() == false) return;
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

        AlertCountText = Loc.F("QaAlertCount", "{0} item(s)", Alerts.Count);
        AlertOpenCountText = summary.Open.ToString(CultureInfo.InvariantCulture);
        AlertBadgeText = Loc.F("QaAlertBadge", "{0} open alert(s)", summary.Open);
        AlertSummaryText = summary.Total == 0
            ? Loc.T("QaAlertNone", "No quality alerts detected in this range.")
            : Loc.F("QaAlertSummary", "{0} open (critical {1} / warning {2}) · {3} under watch · {4} total",
                summary.Open, summary.OpenCritical, summary.OpenWarning, summary.Acknowledged, summary.Total);

        SelectedAlert = selectedId > 0
            ? Alerts.FirstOrDefault(x => x.Id == selectedId) ?? Alerts.FirstOrDefault(x => x.CanAct) ?? Alerts.FirstOrDefault()
            : Alerts.FirstOrDefault(x => x.CanAct) ?? Alerts.FirstOrDefault();
    }

    private AlertItemView ToAlertItem(QualityAlert alert) => new()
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
        IsCritical = alert.Severity == QualityAlertSeverity.Critical,
        IsWarning = alert.Severity == QualityAlertSeverity.Warning,
        IsOpen = alert.Status == QualityAlertStatus.Open,
        IsAcknowledged = alert.Status == QualityAlertStatus.Acknowledged,
        IsResolved = alert.Status == QualityAlertStatus.Resolved,
        CanAct = alert.Status != QualityAlertStatus.Resolved,
        IsChartable = !string.IsNullOrEmpty(alert.ItemKey)
    };

    private static string BuildAlertDetail(QualityAlert alert)
    {
        if (alert.CenterLine is double cl && alert.Ucl is double ucl && alert.Lcl is double lcl)
            return Loc.F("QaAlertSpc", "CL {0:0.###} · UCL {1:0.###} · LCL {2:0.###} {3}", cl, ucl, lcl, alert.Unit);

        if (alert.Kind == QualityAlertKind.NgSpike)
            return Loc.F("QaAlertNgRun", "{0} consecutive NG unit(s)", alert.ViolationCount);

        return alert.Message;
    }

    private static string KindLabel(QualityAlertKind kind) => kind switch
    {
        QualityAlertKind.BeyondLimits => Loc.T("QaKindBeyondLimits", "Point beyond control limit"),
        QualityAlertKind.ContinuousShift => Loc.T("QaKindShift", "Continuous shift"),
        QualityAlertKind.VolatilitySpike => Loc.T("QaKindVolatility", "Volatility spike"),
        QualityAlertKind.NgSpike => Loc.T("QaKindNgSpike", "NG run"),
        _ => kind.ToString()
    };

    private static string RuleLabel(string ruleKey) => ruleKey switch
    {
        QualityAlertRules.BeyondLimits => Loc.T("QaRuleBeyondLimits", "One point outside the ±3σ control limit"),
        QualityAlertRules.RunShift => Loc.T("QaRuleRunShift", "7 or more points on one side of the centre line"),
        QualityAlertRules.MovingRange => Loc.T("QaRuleMovingRange", "Moving range over its upper control limit"),
        QualityAlertRules.NgRun => Loc.T("QaRuleNgRun", "Consecutive NG units"),
        _ => ruleKey
    };

    private static string StatusLabel(QualityAlertStatus status) => status switch
    {
        QualityAlertStatus.Acknowledged => Loc.T("QaStatusAck", "Acknowledged"),
        QualityAlertStatus.Resolved => Loc.T("QaStatusResolved", "Resolved"),
        _ => Loc.T("QaStatusOpen", "Open")
    };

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
        if (total < 60) return total.ToString(CultureInfo.InvariantCulture) + " s";

        int hours = total / 3600;
        int minutes = (total % 3600) / 60;
        int rest = total % 60;

        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{rest:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{rest:00}");
    }

    private static string FormatSeconds(double seconds)
    {
        if (seconds <= 0) return "0.0 s";
        if (seconds < 60) return seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

        int totalSeconds = (int)Math.Round(seconds);
        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int rest = totalSeconds % 60;

        if (hours > 0)
            return rest > 0
                ? $"{hours} h {minutes} min {rest} s"
                : $"{hours} h {minutes} min";

        return rest > 0
            ? $"{minutes} min {rest} s"
            : $"{minutes} min";
    }

    private static string ItemLabel(string key) => key switch
    {
        QualityStatisticsKeys.ItemFlow => Loc.T("QaItemFlow", "Air flow"),
        QualityStatisticsKeys.ItemPower => Loc.T("QaItemPower", "Input power"),
        QualityStatisticsKeys.ItemCurrent => Loc.T("QaItemCurrent", "Open current"),
        QualityStatisticsKeys.ItemP2 => Loc.T("QaItemP2", "Suction power"),
        QualityStatisticsKeys.ItemEfficiency => Loc.T("QaItemEfficiency", "Efficiency"),
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Full Closed Vacuum"),
        QualityStatisticsKeys.UnknownReason => Loc.T("QaItemUnknown", "Unidentified"),
        _ => key
    };

    // ── 导出 ───────────────────────────────────────────────────────────────
}
