using System.Windows;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的下钻与页签部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// </summary>
public sealed partial class QualityStatsViewModel
{
    [RelayCommand]
    private Task DrillDownBucketAsync(QualityBucketItem? item)
    {
        if (item == null || _summary == null) return Task.CompletedTask;

        bool modelBucket = _summary.GroupBy == QualityGroupBy.Model;
        return RequestDrilldownAsync(new QualityDrilldownRequest(
            Source: QualityDrilldownSource.Bucket,
            FromInclusive: modelBucket ? _summary.From.Date : item.Start,
            ToExclusive: modelBucket ? _summary.To.Date.AddDays(1) : item.End,
            ModelName: item.ModelName,
            LineNum: _summary.LineNum,
            Standard: _summary.Standard));
    }

    [RelayCommand]
    private Task DrillDownNgReasonAsync(NgReasonItemView? item)
    {
        if (item == null || _summary == null) return Task.CompletedTask;

        return RequestDrilldownAsync(new QualityDrilldownRequest(
            Source: QualityDrilldownSource.NgReason,
            FromInclusive: _summary.From.Date,
            ToExclusive: _summary.To.Date.AddDays(1),
            ModelName: _summary.ModelName,
            LineNum: _summary.LineNum,
            Result: "NG",
            ItemKey: item.Key,
            ItemMustBeNg: true,
            Standard: _summary.Standard));
    }

    [RelayCommand]
    private Task DrillDownCapabilityAsync(CapabilityItemView? item)
    {
        if (item == null || _summary == null) return Task.CompletedTask;

        return RequestDrilldownAsync(new QualityDrilldownRequest(
            Source: QualityDrilldownSource.Capability,
            FromInclusive: _summary.From.Date,
            ToExclusive: _summary.To.Date.AddDays(1),
            ModelName: item.ModelName,
            LineNum: _summary.LineNum,
            ItemKey: item.ItemKey,
            SpecVersionKey: item.SpecVersionKey,
            Standard: _summary.Standard));
    }

    [RelayCommand]
    private Task DrillDownAlertHistoryAsync()
    {
        var item = SelectedAlert;
        if (item == null) return Task.CompletedTask;

        return RequestDrilldownAsync(new QualityDrilldownRequest(
            Source: QualityDrilldownSource.Alert,
            FromInclusive: item.WindowStart,
            ToExclusive: item.WindowEndExclusive,
            ModelName: item.ModelName,
            LineNum: _summary?.LineNum,
            Result: string.IsNullOrEmpty(item.ItemKey) ? "NG" : null,
            ItemKey: string.IsNullOrEmpty(item.ItemKey) ? null : item.ItemKey,
            Standard: _summary?.Standard));
    }

    private Task RequestDrilldownAsync(QualityDrilldownRequest request)
    {
        if (request.ToExclusive <= request.FromInclusive) return Task.CompletedTask;
        return DrilldownRequested?.Invoke(request) ?? Task.CompletedTask;
    }

    [RelayCommand]
    private void ShowOverviewTab() => SelectedTabIndex = 0;

    [RelayCommand]
    private void ShowAlertsTab() => SelectedTabIndex = 1;

    [RelayCommand]
    private void ShowCapabilityTab() => SelectedTabIndex = 2;

    [RelayCommand]
    private void ShowInsightsTab() => SelectedTabIndex = 3;

    [RelayCommand]
    private void ShowAdvancedTab() => SelectedTabIndex = 4;

    [RelayCommand]
    private void ShowSpcTab() => SelectedTabIndex = 5;

    [RelayCommand]
    private void ShowCurveTab() => SelectedTabIndex = 6;

    [RelayCommand]
    private void OpenAlertCapability() => NavigateToAlertContext(2);

    [RelayCommand]
    private void OpenAlertInsights() => NavigateToAlertContext(3);

    /// <summary>带当前告警的机型跳到过程能力/深入分析，日期等筛选条件保持不变。</summary>
    private void NavigateToAlertContext(int tabIndex)
    {
        string modelName = SelectedAlert?.ModelName ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(modelName))
        {
            var option = ModelOptions.FirstOrDefault(x =>
                string.Equals(x.Value, modelName, StringComparison.OrdinalIgnoreCase));
            if (option != null) SelectedModel = option;
        }

        SelectedTabIndex = tabIndex;
    }

    [RelayCommand]
    private Task AcknowledgeAlertAsync() => ActOnAlertAsync(resolve: false);

    [RelayCommand]
    private Task ResolveAlertAsync() => ActOnAlertAsync(resolve: true);

    private async Task ActOnAlertAsync(bool resolve)
    {
        if (_alertService == null) return;

        var item = SelectedAlert;
        if (item == null)
        {
            UiNotifier.Warning(Loc.T("QaAlertPick", "Select an alert first."));
            return;
        }

        if (resolve)
        {
            var confirm = UiNotifier.ShowDialog(
                null,
                Loc.F("QaAlertResolveConfirm", "Mark this alert as resolved?\n{0} · {1} · {2}",
                    item.ModelName, item.ItemLabel, item.KindText),
                Loc.T("QaAlertResolveTitle", "Resolve alert"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
        }

        string user = LocalUser.UserName;
        string? note = string.IsNullOrWhiteSpace(DispositionText) ? null : DispositionText.Trim();

        bool ok;
        try
        {
            ok = resolve
                ? await _alertService.ResolveAsync(item.Id, user, note)
                : await _alertService.AcknowledgeAsync(item.Id, user, note);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Quality alert action failed for {Id}", item.Id);
            UiNotifier.Error(Loc.F("QaAlertActFailed", "Action failed: {0}", ex.Message));
            return;
        }

        if (!ok)
        {
            UiNotifier.Warning(Loc.T("QaAlertGone", "The alert no longer exists. Refreshing..."));
            await ScanAlertsAsync();
            return;
        }

        if (_audit != null)
        {
            string detail = $"{item.ModelName} · {item.ItemLabel} · {item.KindText}";
            if (note != null) detail += $" · {note}";
            await _audit.LogAsync(
                resolve ? AuditActions.ResolveQualityAlert : AuditActions.AcknowledgeQualityAlert,
                $"quality_alert:{item.Id}",
                detail: detail);
        }

        DispositionText = string.Empty;
        UiNotifier.Success(resolve
            ? Loc.T("QaAlertResolved", "Alert resolved.")
            : Loc.T("QaAlertAcked", "Alert acknowledged."));

        await EvaluateAlertsAsync(BuildQuery(), notify: false);
    }

    private bool _suppressAlertSelectionEffects;
    private int _alertChartVersion;
    private string? _alertChartError;

    partial void OnSelectedAlertChanged(AlertItemView? value)
    {
        if (_suppressAlertSelectionEffects) return;

        // 处置说明属于单条预警：切换选中项必须清空输入框，
        // 避免把上一条预警的备注提交到当前这条上。
        DispositionText = string.Empty;
        _ = LoadAlertChartAsync(value);
    }

    private async Task LoadAlertChartAsync(AlertItemView? item)
    {
        int version = ++_alertChartVersion;
        _alertChartError = null;

        if (_alertService == null)
        {
            AlertChart = null;
            return;
        }

        if (item == null || string.IsNullOrEmpty(item.ItemKey))
        {
            AlertChart = null;
            ApplyAlertChartLabels(item, hasChart: false);
            return;
        }

        try
        {
            var chart = await _alertService.BuildChartAsync(item.ModelName, item.ItemKey, FromDate.Date, ToDate.Date);
            // 快速切换预警时旧查询可能晚到：只接受最后一次选中项的图表结果。
            if (version != _alertChartVersion) return;
            AlertChart = chart;
            ApplyAlertChartLabels(item, chart is { HasPoints: true });
        }
        catch (Exception ex)
        {
            if (version != _alertChartVersion) return;
            Log.Warning(ex, "Build SPC control chart failed");
            AlertChart = null;
            _alertChartError = ex.Message;
            ApplyAlertChartLabels(item, hasChart: false);
        }
    }

    /// <summary>只按当前语言重算图表标题/空态文案，不重新查库（语言切换用）。</summary>
    private void RefreshAlertChartLabels()
        => ApplyAlertChartLabels(SelectedAlert, AlertChart is { HasPoints: true });

    private void ApplyAlertChartLabels(AlertItemView? item, bool hasChart)
    {
        if (item == null || string.IsNullOrEmpty(item.ItemKey))
        {
            AlertChartTitle = Loc.T("QaAlertChartTitleEmpty", "SPC control chart (X-MR)");
            AlertChartEmpty = Loc.T("QaAlertChartNoItem",
                "This alert is not an SPC deviation on a measurement item, so there is no control chart.");
            return;
        }

        AlertChartTitle = Loc.F("QaAlertChartTitle", "{0} · {1} control chart (X-MR)",
            item.ModelName, ItemLabel(item.ItemKey));
        if (hasChart)
            AlertChartEmpty = string.Empty;
        else if (_alertChartError != null)
            AlertChartEmpty = Loc.F("QaAlertChartFailed", "Failed to build chart: {0}", _alertChartError);
        else
            AlertChartEmpty = Loc.T("QaAlertChartEmpty",
                "Not enough data in the selected range to plot a control chart.");
    }
}
