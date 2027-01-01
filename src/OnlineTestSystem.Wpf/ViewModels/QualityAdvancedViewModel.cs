using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>变更前后对比的一行。</summary>
public sealed class AdvancedChangeItem
{
    public string Key { get; init; } = string.Empty;
    public string TimeText { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string ChangedText { get; init; } = string.Empty;
    public string BeforeText { get; init; } = string.Empty;
    public string AfterText { get; init; } = string.Empty;
    public string CountsText { get; init; } = string.Empty;
    public string YieldsText { get; init; } = string.Empty;
    public string YieldDeltaText { get; init; } = string.Empty;
    public bool IsImproved { get; init; }
    public bool IsDeclined { get; init; }
    public string ItemDeltaText { get; init; } = string.Empty;
    public string Tooltip { get; init; } = string.Empty;
}

/// <summary>缺陷指纹的一行。</summary>
public sealed class AdvancedPatternItem
{
    public string PatternText { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    public string ModelsText { get; init; } = string.Empty;
}

/// <summary>成对超差的一行。</summary>
public sealed class AdvancedPairItem
{
    public string PairText { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
}

/// <summary>设备事件 Pareto 的一行。</summary>
public sealed class AdvancedEventItem
{
    public string DeviceText { get; init; } = string.Empty;
    public string KindText { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    public string CumulativeText { get; init; } = string.Empty;
}

/// <summary>设备事件/规格变更/质量桶合并后的时间线展示行。</summary>
public sealed class AdvancedTimelineItem
{
    public string TimeText { get; init; } = string.Empty;
    public string TypeText { get; init; } = string.Empty;
    public string TitleText { get; init; } = string.Empty;
    public string ScopeText { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public string ImpactText { get; init; } = string.Empty;
    public bool IsProduction { get; init; }
    public bool IsDeviceEvent { get; init; }
    public bool IsSpecChange { get; init; }
    public bool IsDowntime { get; init; }
    public bool IsImproved { get; init; }
    public bool IsDeclined { get; init; }
}

/// <summary>趋势预测的一行。</summary>
public sealed class AdvancedTrendItem
{
    public string ModelName { get; init; } = string.Empty;
    public string ItemLabel { get; init; } = string.Empty;
    public string CurrentCpkText { get; init; } = string.Empty;
    public string ForecastCpkText { get; init; } = string.Empty;
    public string CpkSlopeText { get; init; } = string.Empty;
    public string CurrentMarginText { get; init; } = string.Empty;
    public string ForecastMarginText { get; init; } = string.Empty;
    public string MarginSlopeText { get; init; } = string.Empty;
    public string RiskText { get; init; } = string.Empty;
    public bool IsHigh { get; init; }
    public bool IsWatch { get; init; }
    public string Tooltip { get; init; } = string.Empty;
}

/// <summary>直方图的一个区间。</summary>
public sealed class AdvancedBinItem
{
    public string RangeText { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    public double BarWidth { get; init; }
}

/// <summary>测量值分布的一行（同时作为直方图选择项）。</summary>
public sealed class AdvancedDistributionItem
{
    public string Key { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string ItemLabel { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string MeanText { get; init; } = string.Empty;
    public string StdText { get; init; } = string.Empty;
    public string RangeText { get; init; } = string.Empty;
    public string P5P95Text { get; init; } = string.Empty;
    public string LimitText { get; init; } = string.Empty;
    public string NgText { get; init; } = string.Empty;
    public bool IsCritical { get; init; }
    public string SummaryText { get; init; } = string.Empty;
    public IReadOnlyList<AdvancedBinItem> Bins { get; init; } = Array.Empty<AdvancedBinItem>();
}

/// <summary>
/// “专项分析”标签的独立视图模型：按父页面的查询条件懒加载，
/// 包含变更前后对比、缺陷指纹、停机/设备 Pareto、Cpk 趋势预测与测量值分布。
/// </summary>
public partial class QualityAdvancedViewModel : ObservableObject
{
    private readonly QualityAdvancedAnalysisService _service;
    private QualityQuery? _query;
    private QualityAdvancedSummary? _summary;
    private bool _loaded;
    private int _loadVersion;
    private Task _loadTask = Task.CompletedTask;
    private int _loadTaskVersion = -1;
    private CancellationTokenSource? _loadCts;

    public ObservableCollection<AdvancedChangeItem> ChangeComparisons { get; } = new();
    public ObservableCollection<AdvancedPatternItem> DefectPatterns { get; } = new();
    public ObservableCollection<AdvancedPairItem> DefectPairs { get; } = new();
    public ObservableCollection<AdvancedEventItem> DeviceEventPareto { get; } = new();
    public ObservableCollection<AdvancedTimelineItem> Timeline { get; } = new();
    public ObservableCollection<AdvancedTrendItem> TrendForecasts { get; } = new();
    public ObservableCollection<AdvancedDistributionItem> Distributions { get; } = new();
    public ObservableCollection<AdvancedBinItem> DistributionBins { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = string.Empty;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private string _emptyHint = string.Empty;
    [ObservableProperty] private string _errorText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    [ObservableProperty] private bool _hasChanges;
    [ObservableProperty] private bool _hasPatterns;
    [ObservableProperty] private bool _hasPairs;
    [ObservableProperty] private bool _hasEvents;
    [ObservableProperty] private bool _hasTimeline;
    [ObservableProperty] private bool _timelineTruncated;
    [ObservableProperty] private bool _hasTrends;
    [ObservableProperty] private bool _hasDistributions;
    [ObservableProperty] private bool _hasBins;

    [ObservableProperty] private string _downtimeText = string.Empty;
    [ObservableProperty] private string _changesHint = string.Empty;
    [ObservableProperty] private string _patternsHint = string.Empty;
    [ObservableProperty] private string _eventsHint = string.Empty;
    [ObservableProperty] private string _timelineHint = string.Empty;
    [ObservableProperty] private string _trendHint = string.Empty;
    [ObservableProperty] private string _distributionHint = string.Empty;
    [ObservableProperty] private string _histogramTitle = string.Empty;
    [ObservableProperty] private string _selectedDistributionTitle = string.Empty;
    [ObservableProperty] private string _selectedDistributionSummary = string.Empty;

    [ObservableProperty] private AdvancedDistributionItem? _selectedDistribution;

    public QualityAdvancedViewModel(QualityAdvancedAnalysisService service)
    {
        _service = service;
        BusyText = Loc.T("QaAdvBusy", "Computing advanced analysis...");
        EmptyHint = Loc.T("QaAdvEmpty", "No test records in the selected range.");
        ChangesHint = Loc.T("QaAdvChangesHint", "Compare 7 days before and after each spec snapshot change.");
        PatternsHint = Loc.T("QaAdvPatternsHint", "Measurement items failing together on the same unit.");
        EventsHint = Loc.T("QaAdvEventsHint", "Device events grouped by device and kind; line stops use the 10-minute rule.");
        TimelineHint = Loc.T(
            "QaAdvTimelineHint",
            "Latest first. Hourly quality, device events, line stops and spec changes share one timeline.");
        TrendHint = Loc.T("QaAdvTrendHint", "Linear extrapolation over daily buckets (7 days ahead); direction only.");
        DistributionHint = Loc.T("QaAdvDistHint", "Select a row to view its histogram; limits come from the latest spec snapshot.");
        HistogramTitle = Loc.T("QaAdvHistogram", "Distribution histogram");
    }

    /// <summary>筛选条件变化后调用：作废旧查询并取消仍在运行的分析，下次进入标签时按最新条件重载。</summary>
    public void Invalidate(QualityQuery query)
    {
        _query = query;
        _loaded = false;
        _loadVersion++;
        CancelLoad();
    }

    /// <summary>进入“专项分析”标签时调用；已加载且条件未变时直接复用，进行中的查询复用同一任务。</summary>
    public Task EnsureLoadedAsync()
    {
        if (_loaded || _query == null) return Task.CompletedTask;

        int version = _loadVersion;
        if (_loadTaskVersion == version && !_loadTask.IsCompleted)
            return _loadTask;

        var query = _query;
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _loadTaskVersion = version;
        _loadTask = LoadCoreAsync(version, query, cts);
        return _loadTask;
    }

    private async Task LoadCoreAsync(int version, QualityQuery query, CancellationTokenSource cts)
    {
        try
        {
            IsBusy = true;
            ErrorText = string.Empty;
            var summary = await _service.BuildAsync(query, cts.Token);
            if (version != _loadVersion) return;

            Apply(summary);
            _loaded = true;
        }
        catch (OperationCanceledException)
        {
            // 取消不视为错误：新条件会启动新的加载任务。
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;

            Log.Error(ex, "Quality advanced analysis failed");
            ErrorText = Loc.F("QaAdvError", "Advanced analysis failed: {0}", ex.Message);
            HasData = false;
        }
        finally
        {
            cts.Dispose();
            if (version == _loadVersion) IsBusy = false;
        }
    }

    private void CancelLoad()
    {
        var cts = _loadCts;
        _loadCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>语言切换后重算所有展示文案，不重新查库。</summary>
    public void RefreshLocalizedText()
    {
        BusyText = Loc.T("QaAdvBusy", "Computing advanced analysis...");
        EmptyHint = Loc.T("QaAdvEmpty", "No test records in the selected range.");
        ChangesHint = Loc.T("QaAdvChangesHint", "Compare 7 days before and after each spec snapshot change.");
        PatternsHint = Loc.T("QaAdvPatternsHint", "Measurement items failing together on the same unit.");
        EventsHint = Loc.T("QaAdvEventsHint", "Device events grouped by device and kind; line stops use the 10-minute rule.");
        TimelineHint = Loc.T(
            "QaAdvTimelineHint",
            "Latest first. Hourly quality, device events, line stops and spec changes share one timeline.");
        TrendHint = Loc.T("QaAdvTrendHint", "Linear extrapolation over daily buckets (7 days ahead); direction only.");
        DistributionHint = Loc.T("QaAdvDistHint", "Select a row to view its histogram; limits come from the latest spec snapshot.");
        HistogramTitle = Loc.T("QaAdvHistogram", "Distribution histogram");
        if (_summary != null) Apply(_summary);
    }

    partial void OnSelectedDistributionChanged(AdvancedDistributionItem? value)
    {
        DistributionBins.Clear();
        if (value == null)
        {
            HasBins = false;
            SelectedDistributionTitle = string.Empty;
            SelectedDistributionSummary = string.Empty;
            return;
        }

        foreach (var bin in value.Bins)
            DistributionBins.Add(bin);

        HasBins = DistributionBins.Count > 0;
        SelectedDistributionTitle = $"{value.ModelName} · {value.ItemLabel}";
        SelectedDistributionSummary = value.SummaryText;
    }

    private void Apply(QualityAdvancedSummary summary)
    {
        _summary = summary;
        HasData = summary.HasData || summary.HasDeviceEvents;
        EmptyHint = Loc.T("QaAdvEmpty", "No test records in the selected range.");

        ApplyChanges(summary.ChangeComparisons);
        ApplyPatterns(summary.DefectPatterns, summary.DefectPairs);
        ApplyEvents(summary.DeviceEventPareto, summary.Downtime);
        ApplyTimeline(summary.Timeline, summary.TimelineTruncated);
        ApplyTrends(summary.TrendForecasts);
        ApplyDistributions(summary.Distributions);
    }

    private void ApplyChanges(IReadOnlyList<ChangeComparisonRow> rows)
    {
        ChangeComparisons.Clear();
        foreach (var row in rows)
        {
            string changed = row.ChangedKeys.Count == 0
                ? "—"
                : string.Join(Loc.T("QaAdvJoin", " · "), row.ChangedKeys.Select(ChangeKeyLabel));

            string before = Loc.F("QaAdvBeforeAfter", "{0} unit(s) · {1}%", row.BeforeCount, row.BeforeYieldPercent);
            string after = Loc.F("QaAdvBeforeAfter", "{0} unit(s) · {1}%", row.AfterCount, row.AfterYieldPercent);
            string delta = row.BeforeCount == 0 || row.AfterCount == 0
                ? "—"
                : FormatSigned(row.YieldDeltaPoints, "+0.0;-0.0;0", " " + Loc.T("QaUnitPoint", "pt"));

            string itemDelta = "—";
            if (row.HasItemDelta)
            {
                itemDelta = Loc.F(
                    "QaAdvItemDelta",
                    "{0} {1} → {2} {3} · Δ {4}% of width",
                    ItemLabel(row.TopItemKey),
                    FormatNumber(row.BeforeItemMean),
                    FormatNumber(row.AfterItemMean),
                    row.TopItemUnit,
                    FormatSigned(row.ItemDeltaPercentOfWidth, "+0.0;-0.0;0", string.Empty));
            }

            ChangeComparisons.Add(new AdvancedChangeItem
            {
                Key = $"{row.ModelName}|{row.ChangedAt:O}",
                TimeText = row.ChangedAt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                ModelName = string.IsNullOrWhiteSpace(row.ModelName) ? "—" : row.ModelName,
                ChangedText = changed,
                BeforeText = before,
                AfterText = after,
                CountsText = Loc.F("QaAdvCounts", "{0} → {1} unit(s)", row.BeforeCount, row.AfterCount),
                YieldsText = $"{row.BeforeYieldPercent:0.0}% → {row.AfterYieldPercent:0.0}%",
                YieldDeltaText = delta,
                IsImproved = row.BeforeCount > 0 && row.AfterCount > 0 && row.YieldDeltaPoints > 0.05,
                IsDeclined = row.BeforeCount > 0 && row.AfterCount > 0 && row.YieldDeltaPoints < -0.05,
                ItemDeltaText = itemDelta,
                Tooltip = $"{changed}\n{before} → {after}\n{itemDelta}"
            });
        }

        HasChanges = ChangeComparisons.Count > 0;
    }

    private void ApplyPatterns(IReadOnlyList<DefectPatternRow> patterns, IReadOnlyList<DefectPairRow> pairs)
    {
        DefectPatterns.Clear();
        foreach (var row in patterns)
        {
            string pattern = row.ItemKeys.Count == 0
                ? Loc.T("QaAdvUnknownItem", "Unlocated")
                : string.Join(" + ", row.ItemKeys.Select(ItemLabel));
            string models = row.Models.Count == 0
                ? "—"
                : string.Join(Loc.T("QaAdvJoin", " · "), row.Models.Where(m => !string.IsNullOrWhiteSpace(m)));

            DefectPatterns.Add(new AdvancedPatternItem
            {
                PatternText = pattern,
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                PercentText = PercentText(row.PercentOfNg),
                ModelsText = string.IsNullOrWhiteSpace(models) ? "—" : models
            });
        }

        DefectPairs.Clear();
        foreach (var row in pairs)
        {
            DefectPairs.Add(new AdvancedPairItem
            {
                PairText = $"{ItemLabel(row.ItemA)} + {ItemLabel(row.ItemB)}",
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                PercentText = PercentText(row.PercentOfNg)
            });
        }

        HasPatterns = DefectPatterns.Count > 0;
        HasPairs = DefectPairs.Count > 0;
    }

    private void ApplyEvents(IReadOnlyList<DeviceEventParetoRow> rows, DowntimeSummary downtime)
    {
        DeviceEventPareto.Clear();
        foreach (var row in rows)
        {
            DeviceEventPareto.Add(new AdvancedEventItem
            {
                DeviceText = DeviceLabel(row.Device),
                KindText = EventKindLabel(row.Kind),
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                PercentText = PercentText(row.Percent),
                CumulativeText = PercentText(row.CumulativePercent)
            });
        }

        HasEvents = DeviceEventPareto.Count > 0;
        DowntimeText = downtime.StopCount == 0
            ? Loc.T("QaAdvStopNone", "No line stop longer than 10 minutes in this range.")
            : Loc.F(
                "QaAdvStopSummary",
                "{0} line stop(s) · {1} min total · {2} min average · {3} min longest",
                downtime.StopCount,
                downtime.TotalMinutes,
                downtime.AverageMinutes,
                downtime.LongestMinutes);
    }

    private void ApplyTimeline(
        IReadOnlyList<QualityTimelineEntry> entries,
        bool truncated)
    {
        Timeline.Clear();
        TimelineTruncated = truncated;

        foreach (var entry in entries)
        {
            string typeText;
            string titleText;
            string detailText;
            string impactText = BuildTimelineImpact(entry);

            switch (entry.Kind)
            {
                case QualityTimelineEntryKind.Production:
                    typeText = Loc.T("QaAdvTimelineProduction", "Hourly quality");
                    titleText = Loc.F(
                        "QaAdvTimelineProductionTitle",
                        "{0}% yield · {1} tested · OK {2} · NG {3}",
                        entry.YieldPercent,
                        entry.Total,
                        entry.Ok,
                        entry.Ng);
                    detailText = entry.Until.HasValue
                        ? Loc.F(
                            "QaAdvTimelineProductionWindow",
                            "{0:HH:mm} ~ {1:HH:mm}",
                            entry.At,
                            entry.Until.Value)
                        : string.Empty;
                    break;

                case QualityTimelineEntryKind.DeviceEvent:
                    typeText = Loc.T("QaAdvTimelineDevice", "Device event");
                    titleText = $"{DeviceLabel(entry.Device)} · {EventKindLabel(entry.EventKind)}";
                    detailText = string.IsNullOrWhiteSpace(entry.Message)
                        ? Loc.T("QaAdvTimelineNoMessage", "No event detail recorded.")
                        : entry.Message;
                    break;

                case QualityTimelineEntryKind.SpecChange:
                    typeText = Loc.T("QaAdvTimelineSpec", "Specification change");
                    titleText = Loc.T("QaAdvTimelineSpecTitle", "Specification version changed");
                    detailText = entry.ChangedKeys.Count == 0
                        ? Loc.T("QaAdvTimelineSpecUnknown", "Changed fields were not identified.")
                        : string.Join(
                            Loc.T("QaAdvJoin", " · "),
                            entry.ChangedKeys.Select(ChangeKeyLabel));
                    break;

                default:
                    typeText = Loc.T("QaAdvTimelineDowntime", "Line stop");
                    double minutes = entry.Until.HasValue
                        ? Math.Round((entry.Until.Value - entry.At).TotalMinutes, 1)
                        : 0;
                    titleText = Loc.F(
                        "QaAdvTimelineDowntimeTitle",
                        "Line stopped for {0} min",
                        minutes);
                    detailText = entry.Until.HasValue
                        ? Loc.F(
                            "QaAdvTimelineDowntimeWindow",
                            "{0:MM-dd HH:mm:ss} ~ {1:MM-dd HH:mm:ss}",
                            entry.At,
                            entry.Until.Value)
                        : string.Empty;
                    break;
            }

            Timeline.Add(new AdvancedTimelineItem
            {
                TimeText = entry.At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                TypeText = typeText,
                TitleText = titleText,
                ScopeText = BuildTimelineScope(entry),
                DetailText = detailText,
                ImpactText = impactText,
                IsProduction = entry.Kind == QualityTimelineEntryKind.Production,
                IsDeviceEvent = entry.Kind == QualityTimelineEntryKind.DeviceEvent,
                IsSpecChange = entry.Kind == QualityTimelineEntryKind.SpecChange,
                IsDowntime = entry.Kind == QualityTimelineEntryKind.Downtime,
                IsImproved = entry.YieldDeltaPoints > 0.05,
                IsDeclined = entry.YieldDeltaPoints < -0.05
            });
        }

        HasTimeline = Timeline.Count > 0;
    }

    private static string BuildTimelineScope(QualityTimelineEntry entry)
    {
        var scope = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.ModelName))
            scope.Add(entry.ModelName);
        if (entry.LineNum.HasValue)
            scope.Add(Loc.F("QaAdvTimelineLine", "Line {0}", entry.LineNum.Value));
        if (entry.Kind == QualityTimelineEntryKind.DeviceEvent)
            scope.Add(Loc.T("QaAdvTimelineAllModels", "All records in current filter"));
        return string.Join(Loc.T("QaAdvJoin", " · "), scope);
    }

    private static string BuildTimelineImpact(QualityTimelineEntry entry)
    {
        if (entry.Kind == QualityTimelineEntryKind.Production)
            return entry.Ng == 0
                ? Loc.T("QaAdvTimelineNoNg", "No NG in this hour")
                : Loc.F("QaAdvTimelineNgCount", "NG {0} of {1}", entry.Ng, entry.Total);

        if (!entry.BeforeYieldPercent.HasValue && !entry.AfterYieldPercent.HasValue)
            return string.Empty;

        string before = entry.BeforeYieldPercent.HasValue
            ? PercentText(entry.BeforeYieldPercent.Value)
            : "—";
        string after = entry.AfterYieldPercent.HasValue
            ? PercentText(entry.AfterYieldPercent.Value)
            : "—";
        string delta = entry.YieldDeltaPoints.HasValue
            ? FormatSigned(entry.YieldDeltaPoints, "+0.0;-0.0;0", " " + Loc.T("QaUnitPoint", "pt"))
            : "—";

        return Loc.F(
            "QaAdvTimelineImpact",
            "Yield: before {0} · after {1} · Δ {2}",
            before,
            after,
            delta);
    }

    private void ApplyTrends(IReadOnlyList<TrendForecastRow> rows)
    {
        TrendForecasts.Clear();
        foreach (var row in rows)
        {
            string riskText = row.Risk switch
            {
                TrendRiskLevel.High => Loc.T("QaAdvRiskHigh", "High"),
                TrendRiskLevel.Watch => Loc.T("QaAdvRiskWatch", "Watch"),
                _ => Loc.T("QaAdvRiskNormal", "Normal")
            };

            TrendForecasts.Add(new AdvancedTrendItem
            {
                ModelName = string.IsNullOrWhiteSpace(row.ModelName) ? "—" : row.ModelName,
                ItemLabel = ItemLabel(row.ItemKey),
                CurrentCpkText = FormatNumber(row.CurrentCpk),
                ForecastCpkText = FormatNumber(row.ForecastCpk),
                CpkSlopeText = FormatSigned(row.CpkDeltaPerDay, "+0.000;-0.000;0", string.Empty),
                CurrentMarginText = row.CurrentP5MarginPercent.HasValue ? PercentText(row.CurrentP5MarginPercent.Value) : "—",
                ForecastMarginText = row.ForecastP5MarginPercent.HasValue ? PercentText(row.ForecastP5MarginPercent.Value) : "—",
                MarginSlopeText = FormatSigned(row.MarginDeltaPerDay, "+0.00;-0.00;0", " pp"),
                RiskText = riskText,
                IsHigh = row.Risk == TrendRiskLevel.High,
                IsWatch = row.Risk == TrendRiskLevel.Watch,
                Tooltip = Loc.F(
                    "QaAdvTrendTooltip",
                    "{0} · {1}: {2} sample(s) over {3} day bucket(s).",
                    row.ModelName,
                    ItemLabel(row.ItemKey),
                    row.SampleCount,
                    row.BucketCount)
            });
        }

        HasTrends = TrendForecasts.Count > 0;
    }

    private void ApplyDistributions(IReadOnlyList<DistributionRow> rows)
    {
        string? previousKey = SelectedDistribution?.Key;

        Distributions.Clear();
        foreach (var row in rows)
        {
            var bins = BuildBins(row);
            string limitText = row.HasLimits
                ? $"{FormatNumber(row.Lsl)} ~ {FormatNumber(row.Usl)} {row.Unit}".Trim()
                : "—";

            Distributions.Add(new AdvancedDistributionItem
            {
                Key = $"{row.ModelName}|{row.ItemKey}",
                ModelName = string.IsNullOrWhiteSpace(row.ModelName) ? "—" : row.ModelName,
                ItemLabel = ItemLabel(row.ItemKey),
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                MeanText = $"{FormatNumber(row.Mean)} {row.Unit}".Trim(),
                StdText = $"{FormatNumber(row.StdDev)} {row.Unit}".Trim(),
                RangeText = $"{FormatNumber(row.Min)} ~ {FormatNumber(row.Max)} {row.Unit}".Trim(),
                P5P95Text = $"{FormatNumber(row.P5)} ~ {FormatNumber(row.P95)} {row.Unit}".Trim(),
                LimitText = limitText,
                NgText = row.NgCount.ToString(CultureInfo.InvariantCulture),
                IsCritical = row.NgCount > 0,
                SummaryText = row.HasLimits
                    ? Loc.F(
                        "QaAdvDistSummaryLimits",
                        "{0} sample(s) · mean {1} · std {2} · P5 {3} · P95 {4} · NG {5} · limits {6} ~ {7} {8}",
                        row.Count,
                        FormatNumber(row.Mean),
                        FormatNumber(row.StdDev),
                        FormatNumber(row.P5),
                        FormatNumber(row.P95),
                        row.NgCount,
                        FormatNumber(row.Lsl),
                        FormatNumber(row.Usl),
                        row.Unit)
                    : Loc.F(
                        "QaAdvDistSummary",
                        "{0} sample(s) · mean {1} · std {2} · P5 {3} · P95 {4} · NG {5}",
                        row.Count,
                        FormatNumber(row.Mean),
                        FormatNumber(row.StdDev),
                        FormatNumber(row.P5),
                        FormatNumber(row.P95),
                        row.NgCount),
                Bins = bins
            });
        }

        HasDistributions = Distributions.Count > 0;
        SelectedDistribution = Distributions.FirstOrDefault(x => x.Key == previousKey)
                               ?? Distributions.FirstOrDefault();
    }

    private IReadOnlyList<AdvancedBinItem> BuildBins(DistributionRow row)
    {
        if (row.Bins.Count == 0) return Array.Empty<AdvancedBinItem>();

        int max = row.Bins.Max(x => x.Count);
        double scale = max > 0 ? 220.0 / max : 0;

        return row.Bins.Select(bin => new AdvancedBinItem
        {
            RangeText = Loc.F("QaAdvBinRange", "{0} ~ {1}", FormatNumber(bin.From), FormatNumber(bin.To)),
            CountText = bin.Count.ToString(CultureInfo.InvariantCulture),
            PercentText = PercentText(row.Count > 0 ? Math.Round(bin.Count * 100.0 / row.Count, 1) : 0),
            BarWidth = bin.Count > 0 ? Math.Max(2, Math.Round(bin.Count * scale, 1)) : 0
        }).ToList();
    }

    // ── 本地化辅助 ───────────────────────────────────────────────────────

    private static string ChangeKeyLabel(string key) => key switch
    {
        QualityChangeKeys.Snapshot => Loc.T("QaAdvChangeSnapshot", "Spec snapshot"),
        QualityChangeKeys.Steps => Loc.T("QaAdvChangeSteps", "Test steps"),
        QualityChangeKeys.StepOrder => Loc.T("QaAdvChangeStepOrder", "Test step order"),
        QualityChangeKeys.Calibration => Loc.T("QaAdvChangeCalibration", "Calibration profile"),
        QualityChangeKeys.Caliber => Loc.T("QaAdvChangeCaliber", "Test caliber (vacuum / DC)"),
        _ => ItemLabel(key)
    };

    private static string ItemLabel(string key) => QualityLabels.Item(key);

    private static string DeviceLabel(string device) => device switch
    {
        nameof(DeviceKind.Io) => Loc.T("DevIo", "IO board (4I4D)"),
        nameof(DeviceKind.Pressure) => Loc.T("DevPressure", "Vacuum gauge (218A)"),
        nameof(DeviceKind.Electric) => Loc.T("DevElectric", "Power meter (ZWD415)"),
        nameof(DeviceKind.TempHumi) => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
        nameof(DeviceKind.PowerSupply) => Loc.T("DevPowerSupply", "DC power supply (PSU)"),
        nameof(DeviceKind.AcPowerSource) => Loc.T("DevAcPowerSource", "AC power source (HEC-1110)"),
        _ => string.IsNullOrWhiteSpace(device) ? "—" : Loc.T("QaAdvDeviceOther", "Other device")
    };

    private static string EventKindLabel(string kind) => kind switch
    {
        nameof(DeviceEventKind.Disconnected) => Loc.T("EvtDisconnected", "Disconnected"),
        nameof(DeviceEventKind.Reconnected) => Loc.T("EvtReconnected", "Reconnected"),
        nameof(DeviceEventKind.Error) => Loc.T("EvtError", "Communication error"),
        nameof(DeviceEventKind.SelfTest) => Loc.T("EvtSelfTest", "Self test"),
        nameof(DeviceEventKind.NoData) => Loc.T("EvtNoData", "No data"),
        _ => string.IsNullOrWhiteSpace(kind) ? "—" : Loc.T("QaAdvEventOther", "Other event")
    };

    private static string PercentText(double value)
        => value.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string FormatNumber(double? value)
        => value.HasValue ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "—";

    private static string FormatSigned(double? value, string format, string suffix)
        => value.HasValue
            ? value.Value.ToString(format, CultureInfo.InvariantCulture) + suffix
            : "—";
}
