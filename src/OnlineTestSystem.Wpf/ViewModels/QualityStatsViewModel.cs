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

/// <summary>下拉选项：值与本地化显示名分离，语言切换后只刷新显示名。</summary>
public sealed record QualityOption<T>(T Value, string Display);

/// <summary>数据质量健康卡中的单项指标。</summary>
public sealed class QualityDataHealthMetricItem
{
    public string Label { get; init; } = string.Empty;
    public string ValueText { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public bool NeedsAttention { get; init; }
}

/// <summary>同比、环比或目标基准的一行。</summary>
public sealed class QualityComparisonItemView
{
    public string TitleText { get; init; } = string.Empty;
    public string RangeText { get; init; } = string.Empty;
    public string TotalText { get; init; } = string.Empty;
    public string YieldText { get; init; } = string.Empty;
    public string YieldDeltaText { get; init; } = string.Empty;
    public string CpkText { get; init; } = string.Empty;
    public string CpkDeltaText { get; init; } = string.Empty;
    public string TaktText { get; init; } = string.Empty;
    public string TaktDeltaText { get; init; } = string.Empty;
    public bool HasPeriodData { get; init; }
    public bool IsBenchmark { get; init; }
    public bool YieldImproved { get; init; }
    public bool YieldDeclined { get; init; }
    public bool CpkImproved { get; init; }
    public bool CpkDeclined { get; init; }
    public bool TaktImproved { get; init; }
    public bool TaktDeclined { get; init; }
}

/// <summary>分组桶的展示行：柱长用星号宽度，窗口缩放时自动跟随。</summary>
public sealed class QualityBucketItem
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public string? ModelName { get; set; }
    public string Label { get; set; } = string.Empty;
    public string CountText { get; set; } = string.Empty;
    public string YieldText { get; set; } = string.Empty;
    public string NgText { get; set; } = string.Empty;
    public GridLength BarWidth { get; set; } = new(1, GridUnitType.Star);
    public GridLength RestWidth { get; set; } = new(1, GridUnitType.Star);
    public bool BelowTarget { get; set; }
}

/// <summary>NG 原因 Pareto 的展示行。</summary>
public sealed class NgReasonItemView
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string CountText { get; set; } = string.Empty;
    public string PercentText { get; set; } = string.Empty;
    public string CumulativeText { get; set; } = string.Empty;
    public GridLength BarWidth { get; set; } = new(1, GridUnitType.Star);
    public GridLength RestWidth { get; set; } = new(1, GridUnitType.Star);
}

/// <summary>过程能力表的一行。</summary>
public sealed class CapabilityItemView
{
    public string ModelName { get; set; } = string.Empty;
    public string SpecText { get; set; } = string.Empty;
    public string ItemKey { get; set; } = string.Empty;
    public string ItemLabel { get; set; } = string.Empty;
    public string CountText { get; set; } = string.Empty;
    public string MeanText { get; set; } = string.Empty;
    public string LimitsText { get; set; } = string.Empty;
    public string CpText { get; set; } = string.Empty;
    public string CpkText { get; set; } = string.Empty;
    public string PpText { get; set; } = string.Empty;
    public string PpkText { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
    public bool IsCapable { get; set; }
    public bool IsMarginal { get; set; }
    public bool IsInsufficient { get; set; }
    public bool SampleWarning { get; set; }
    public string SampleWarningText { get; set; } = string.Empty;
    public string? SpecVersionKey { get; set; }
    public bool LegacySpecOnly { get; set; }
}

/// <summary>主动质量预警列表的一行。</summary>
public sealed class AlertItemView
{
    public int Id { get; set; }
    public string ItemKey { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string KindText { get; set; } = string.Empty;
    public string SeverityText { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
    public string ItemLabel { get; set; } = string.Empty;
    public string RuleText { get; set; } = string.Empty;
    public string DetectedText { get; set; } = string.Empty;
    public string WindowText { get; set; } = string.Empty;
    public DateTime WindowStart { get; set; }
    public DateTime WindowEndExclusive { get; set; }
    public string DetailText { get; set; } = string.Empty;
    public string DispositionText { get; set; } = string.Empty;
    public bool IsCritical { get; set; }
    public bool IsWarning { get; set; }
    public bool IsOpen { get; set; }
    public bool IsAcknowledged { get; set; }
    public bool IsResolved { get; set; }
    public bool CanAct { get; set; }
    public bool IsChartable { get; set; }
}

/// <summary>
/// 质量统计页：良率趋势、NG 原因 Pareto、过程能力与节拍。
/// 所有筛选条件变化即刷新；语言切换后重算本地化文案，不重新查库。
/// </summary>
public partial class QualityStatsViewModel : ObservableObject, IDisposable
{
    private readonly OnlineTestRepository _repo;
    private readonly QualityStatisticsService _service;
    private readonly QualityAlertService? _alertService;
    private readonly SessionService? _session;
    private readonly AuditLogger? _audit;
    private QualitySummary? _summary;
    private IReadOnlyList<QualityAlert> _alerts = Array.Empty<QualityAlert>();
    private QualityAlertSummary _alertSummary = new(0, 0, 0, 0);
    private bool _ready;

    /// <summary>由主窗口接入历史页；VM 只负责产出筛选条件，不直接依赖页面。</summary>
    public Func<QualityDrilldownRequest, Task>? DrilldownRequested { get; set; }

    public ObservableCollection<QualityBucketItem> Buckets { get; } = new();
    public ObservableCollection<NgReasonItemView> NgReasons { get; } = new();
    public ObservableCollection<CapabilityItemView> Capability { get; } = new();
    public ObservableCollection<AlertItemView> Alerts { get; } = new();
    public ObservableCollection<QualityDataHealthMetricItem> DataHealthMetrics { get; } = new();
    public ObservableCollection<QualityComparisonItemView> Comparisons { get; } = new();
    public ObservableCollection<QualityOption<QualityGroupBy>> GroupOptions { get; } = new();
    public ObservableCollection<QualityOption<string>> ModelOptions { get; } = new();

    [ObservableProperty] private DateTime _fromDate = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime _toDate = DateTime.Today;
    [ObservableProperty] private QualityOption<QualityGroupBy>? _selectedGroup;
    [ObservableProperty] private QualityOption<string>? _selectedModel;
    [ObservableProperty] private double _targetYield = 95;
    [ObservableProperty] private double _targetCpk = 1.33;

    /// <summary>
    /// 页内标签：0 总览 / 1 质量预警 / 2 过程能力 / 3 深入分析 / 4 专项分析。
    /// 保留为 VM 属性，后续“深入分析”“专项分析”按标签懒加载时无需再改视图结构。
    /// </summary>
    [ObservableProperty] private int _selectedTabIndex;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private string _emptyHint = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    [ObservableProperty] private string _rangeText = string.Empty;

    [ObservableProperty] private string _totalText = "0";
    [ObservableProperty] private string _okText = "0";
    [ObservableProperty] private string _ngText = "0";
    [ObservableProperty] private string _yieldText = "0.0%";
    /// <summary>区间良率是否低于目标值，用于把「达标绿/未达标红」的语义带到 KPI 与趋势大字。</summary>
    [ObservableProperty] private bool _yieldBelowTarget;
    [ObservableProperty] private string _trendText = string.Empty;
    [ObservableProperty] private string _ngDetailText = string.Empty;
    [ObservableProperty] private string _ngSummaryText = string.Empty;
    [ObservableProperty] private bool _hasSingleBucket;
    [ObservableProperty] private QualityBucketItem? _singleBucket;
    [ObservableProperty] private string _singleBucketYieldText = string.Empty;
    [ObservableProperty] private bool _singleBucketYieldBelowTarget;
    [ObservableProperty] private string _singleBucketMetaText = string.Empty;
    [ObservableProperty] private string _singleBucketNgText = string.Empty;

    [ObservableProperty] private string _taktAverageText = "—";
    [ObservableProperty] private string _taktMedianText = "—";
    [ObservableProperty] private string _taktP95Text = "—";
    [ObservableProperty] private string _unitsPerHourText = "—";
    [ObservableProperty] private string _idleText = "—";

    [ObservableProperty] private string _bucketCountText = string.Empty;
    [ObservableProperty] private string _ngReasonCountText = string.Empty;
    [ObservableProperty] private string _capabilityCountText = string.Empty;
    [ObservableProperty] private bool _hasCapability;

    // ── 数据质量健康 ─────────────────────────────────────────────────────
    [ObservableProperty] private bool _hasDataHealth;
    [ObservableProperty] private string _dataHealthScoreText = "—";
    [ObservableProperty] private string _dataHealthStatusText = string.Empty;
    [ObservableProperty] private string _dataHealthSummaryText = string.Empty;
    [ObservableProperty] private bool _dataHealthHealthy;
    [ObservableProperty] private bool _dataHealthWatch;
    [ObservableProperty] private bool _dataHealthCritical;
    [ObservableProperty] private string _comparisonNote = string.Empty;
    [ObservableProperty] private bool _hasComparisons;

    // ── 主动质量预警 ───────────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedAlert))]
    private AlertItemView? _selectedAlert;

    [ObservableProperty] private string _dispositionText = string.Empty;
    [ObservableProperty] private string _alertSummaryText = string.Empty;
    [ObservableProperty] private string _alertBadgeText = string.Empty;
    [ObservableProperty] private string _alertOpenCountText = string.Empty;
    [ObservableProperty] private string _alertCountText = string.Empty;

    public bool HasSelectedAlert => SelectedAlert != null;
    [ObservableProperty] private bool _hasAlerts;
    [ObservableProperty] private bool _hasOpenAlert;
    [ObservableProperty] private bool _hasCriticalAlert;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlertChart))]
    private SpcChart? _alertChart;

    public bool HasAlertChart => AlertChart is { HasPoints: true };

    [ObservableProperty] private string _alertChartTitle = string.Empty;
    [ObservableProperty] private string _alertChartEmpty = string.Empty;

    /// <summary>“深入分析”标签的视图模型；未注入服务时为 null（单元测试/设计器）。</summary>
    public QualityInsightsViewModel? Insights { get; }

    /// <summary>“专项分析”标签的视图模型；未注入服务时为 null（单元测试/设计器）。</summary>
    public QualityAdvancedViewModel? Advanced { get; }

    public QualityStatsViewModel(OnlineTestRepository repo, QualityStatisticsService service)
        : this(repo, service, null, null, null, null)
    {
    }

    public QualityStatsViewModel(
        OnlineTestRepository repo,
        QualityStatisticsService service,
        QualityAlertService? alertService,
        SessionService? session = null,
        AuditLogger? audit = null,
        QualityInsightService? insightService = null,
        QualityAdvancedAnalysisService? advancedService = null)
    {
        _repo = repo;
        _service = service;
        _alertService = alertService;
        _session = session;
        _audit = audit;
        Insights = insightService != null ? new QualityInsightsViewModel(insightService) : null;
        Advanced = advancedService != null ? new QualityAdvancedViewModel(advancedService) : null;

        RebuildGroupOptions();
        SelectedGroup = GroupOptions.FirstOrDefault(x => x.Value == QualityGroupBy.Day) ?? GroupOptions.FirstOrDefault();

        App.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>首次进入页面时调用：载入机型列表并做第一次统计。</summary>
    public async Task ActivateAsync()
    {
        try
        {
            var models = await _repo.GetAllModelsAsync();
            ModelOptions.Clear();
            ModelOptions.Add(new QualityOption<string>(string.Empty, Loc.T("QaAllModels", "All models")));
            foreach (var model in models.Select(x => x.ModelName).Distinct(StringComparer.OrdinalIgnoreCase))
                ModelOptions.Add(new QualityOption<string>(model, model));

            SelectedModel = ModelOptions.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Load model list for quality statistics failed");
        }

        _ready = true;
        await RefreshAsync();
    }

    private void OnLanguageChanged(string language)
    {
        RebuildGroupOptions();
        if (_summary != null) ApplySummary(_summary);
        ApplyAlerts(_alerts, _alertSummary);
        Insights?.RefreshLocalizedText();
        Advanced?.RefreshLocalizedText();
    }

    private void RebuildGroupOptions()
    {
        var current = SelectedGroup?.Value ?? QualityGroupBy.Day;

        GroupOptions.Clear();
        GroupOptions.Add(new QualityOption<QualityGroupBy>(QualityGroupBy.Hour, Loc.T("QaGroupHour", "By hour")));
        GroupOptions.Add(new QualityOption<QualityGroupBy>(QualityGroupBy.Shift, Loc.T("QaGroupShift", "By shift")));
        GroupOptions.Add(new QualityOption<QualityGroupBy>(QualityGroupBy.Day, Loc.T("QaGroupDay", "By day")));
        GroupOptions.Add(new QualityOption<QualityGroupBy>(QualityGroupBy.Model, Loc.T("QaGroupModel", "By model")));

        SelectedGroup = GroupOptions.FirstOrDefault(x => x.Value == current) ?? GroupOptions.FirstOrDefault();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsBusy) return;

        try
        {
            IsBusy = true;
            ErrorText = string.Empty;

            if (ToDate.Date < FromDate.Date)
            {
                ErrorText = Loc.T("QaErrRange", "The end date cannot be earlier than the start date.");
                return;
            }

            var query = BuildQuery();
            var summary = await _service.BuildAsync(query);
            ApplySummary(summary);

            // 主动预警：每次刷新顺带扫描当前区间，识别连续偏移/波动异常/不良突增并落库。
            await EvaluateAlertsAsync(query, notify: false);

            // 深入分析/专项分析都是懒加载的：条件变化只标脏，用户停留在对应标签时才重新计算。
            Insights?.Invalidate(query);
            Advanced?.Invalidate(query);
            if (SelectedTabIndex == 3) await EnsureInsightsAsync();
            if (SelectedTabIndex == 4) await EnsureAdvancedAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Quality statistics refresh failed");
            ErrorText = Loc.F("QaErrRefresh", "Statistics failed: {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private QualityQuery BuildQuery() => new(
        From: FromDate.Date,
        To: ToDate.Date,
        ModelName: string.IsNullOrWhiteSpace(SelectedModel?.Value) ? null : SelectedModel!.Value,
        LineNum: null,
        GroupBy: SelectedGroup?.Value ?? QualityGroupBy.Day);

    [RelayCommand]
    private async Task ApplyPresetAsync(string? preset)
    {
        int days = preset switch
        {
            "today" => 1,
            "30" => 30,
            _ => 7
        };

        ToDate = DateTime.Today;
        FromDate = DateTime.Today.AddDays(-(days - 1));
        await RefreshAsync();
    }

    /// <summary>
    /// 把统计结果铺到界面集合里。单独公开是为了让页面测试不落库也能验证展示逻辑。
    /// </summary>
    public void ApplySummary(QualitySummary summary)
    {
        _summary = summary;
        HasData = summary.HasData;
        EmptyHint = summary.HasData ? string.Empty : Loc.T("QaNoData", "No test records in the selected range.");

        RangeText = Loc.F("QaRange", "{0} ~ {1} · shift starts {2:00}:00, {3}h per shift",
            summary.From.ToString("d"),
            summary.To.ToString("d"),
            summary.ShiftStartHour,
            summary.ShiftLengthHours);

        TotalText = summary.Total.ToString(CultureInfo.InvariantCulture);
        OkText = summary.Ok.ToString(CultureInfo.InvariantCulture);
        NgText = summary.Ng.ToString(CultureInfo.InvariantCulture);
        YieldText = summary.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";

        TrendText = Math.Abs(summary.TrendDeltaPoints) < 0.05
            ? Loc.T("QaTrendFlat", "Yield is flat versus the first half of the range")
            : Loc.F("QaTrend", "Second half {0} by {1:0.0} pts vs. first half",
                summary.TrendDeltaPoints > 0
                    ? Loc.T("QaTrendUp", "improved")
                    : Loc.T("QaTrendDown", "dropped"),
                Math.Abs(summary.TrendDeltaPoints));

        NgDetailText = summary.Ng == 0
            ? Loc.T("QaNoNg", "No NG in this range")
            : Loc.F("QaNgDetail", "{0} NG unit(s) · {1} out-of-limit item(s) · {2} without identifiable cause",
                summary.Ng, summary.NgOccurrences, summary.NgWithoutReason);
        NgSummaryText = summary.Ng == 0
            ? Loc.T("QaNoNgShort", "No NG")
            : Loc.F("QaNgSummary", "{0} out-of-limit item(s) · {1} unidentified",
                summary.NgOccurrences, summary.NgWithoutReason);

        ApplyTakt(summary.Takt);
        ApplyBuckets(summary);
        ApplyNgReasons(summary);
        ApplyCapability(summary);
        ApplyDataHealth(summary.DataHealth);
        ApplyComparisons(summary.Comparisons);
    }

    private void ApplyTakt(TaktStats takt)
    {
        if (takt.SampleCount == 0)
        {
            TaktAverageText = "—";
            // 没有节拍数据时副文本留空，避免主副两行都挂一个「—」
            TaktMedianText = string.Empty;
            TaktP95Text = string.Empty;
            UnitsPerHourText = "—";
            IdleText = Loc.T("QaTaktNoData", "At least two tests are needed to compute takt time.");
            return;
        }

        TaktAverageText = FormatSeconds(takt.AverageSeconds);
        TaktP95Text = FormatSeconds(takt.P95Seconds);
        TaktMedianText = Loc.F("QaTaktMedianP95", "Median {0} · P95 {1}",
            FormatSeconds(takt.MedianSeconds), TaktP95Text);
        UnitsPerHourText = takt.UnitsPerHour.ToString("0.0", CultureInfo.InvariantCulture);
        IdleText = takt.IdleCount == 0
            ? Loc.F("QaIdleNone", "No line stop over {0} min · {1} interval(s) sampled",
                (int)Math.Round(QualityStatisticsService.DefaultIdleThresholdSeconds / 60), takt.SampleCount)
            : Loc.F("QaIdle", "{0} line stop(s), {1} in total · {2} interval(s) sampled",
                takt.IdleCount, FormatSeconds(takt.IdleSeconds), takt.SampleCount);
    }

    private void ApplyBuckets(QualitySummary summary)
    {
        Buckets.Clear();
        foreach (var bucket in summary.Buckets)
        {
            double ratio = Math.Clamp(bucket.YieldPercent / 100.0, 0, 1);
            Buckets.Add(new QualityBucketItem
            {
                Start = bucket.Start,
                End = bucket.End,
                ModelName = summary.ModelName
                    ?? (summary.GroupBy == QualityGroupBy.Model ? bucket.Key : null),
                Label = bucket.Label,
                CountText = Loc.F("QaBucketCount", "{0} pcs · OK {1} · NG {2}", bucket.Total, bucket.Ok, bucket.Ng),
                YieldText = bucket.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                NgText = bucket.Ng > 0
                    ? Loc.F("QaBucketNg", "NG {0}", bucket.Ng)
                    : string.Empty,
                BarWidth = new GridLength(Math.Max(0.001, ratio), GridUnitType.Star),
                RestWidth = new GridLength(Math.Max(0.001, 1 - ratio), GridUnitType.Star),
                BelowTarget = bucket.Total > 0 && bucket.YieldPercent < TargetYield
            });
        }

        BucketCountText = Loc.F("QaBucketCount2", "{0} group(s)", summary.Buckets.Count);
        HasSingleBucket = summary.Buckets.Count == 1;
        SingleBucket = HasSingleBucket ? Buckets[0] : null;
        // 目标良率改变时会只重算 Buckets，因此两个「低于目标」标志都在这里更新
        YieldBelowTarget = summary.HasData && summary.YieldPercent < TargetYield;
        if (HasSingleBucket)
        {
            var bucket = summary.Buckets[0];
            SingleBucketYieldText = bucket.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            SingleBucketYieldBelowTarget = bucket.Total > 0 && bucket.YieldPercent < TargetYield;
            SingleBucketMetaText = Loc.F("QaSingleBucketMeta", "{0} · {1} pcs tested", bucket.Label, bucket.Total);
            SingleBucketNgText = bucket.Ng > 0
                ? Loc.F("QaSingleBucketNg", "{0} NG · target {1:0.0}%", bucket.Ng, TargetYield)
                : Loc.F("QaSingleBucketOk", "All units within limits · target {0:0.0}%", TargetYield);
        }
        else
        {
            SingleBucket = null;
            SingleBucketYieldText = string.Empty;
            SingleBucketYieldBelowTarget = false;
            SingleBucketMetaText = string.Empty;
            SingleBucketNgText = string.Empty;
        }
    }

    private void ApplyNgReasons(QualitySummary summary)
    {
        NgReasons.Clear();
        int max = summary.NgReasons.Count > 0 ? summary.NgReasons.Max(x => x.Count) : 0;

        foreach (var reason in summary.NgReasons)
        {
            double ratio = max > 0 ? reason.Count / (double)max : 0;
            NgReasons.Add(new NgReasonItemView
            {
                Key = reason.Key,
                Label = ItemLabel(reason.Key),
                CountText = reason.Count.ToString(CultureInfo.InvariantCulture),
                PercentText = reason.Percent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                CumulativeText = reason.CumulativePercent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                BarWidth = new GridLength(Math.Max(0.001, ratio), GridUnitType.Star),
                RestWidth = new GridLength(Math.Max(0.001, 1 - ratio), GridUnitType.Star)
            });
        }

        NgReasonCountText = Loc.F("QaNgReasonCount", "{0} cause(s)", summary.NgReasons.Count);
    }

    private void ApplyCapability(QualitySummary summary)
    {
        Capability.Clear();
        foreach (var row in summary.Capability)
        {
            double? index = row.Cpk ?? row.Ppk;
            var item = new CapabilityItemView
            {
                ModelName = row.ModelName,
                SpecText = row.LimitsFromSnapshot && row.SpecFrom is { } specFrom
                    ? Loc.F("QaSpecFrom", "From {0:MM-dd HH:mm}", specFrom)
                    : Loc.T("QaSpecNoSnapshot", "No snapshot · current limits"),
                ItemKey = row.ItemKey,
                ItemLabel = ItemLabel(row.ItemKey),
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                MeanText = $"{row.Mean.ToString("0.###", CultureInfo.InvariantCulture)} {row.Unit}".TrimEnd(),
                LimitsText = row.HasLimits
                    ? $"{row.Lsl:0.###} ~ {row.Usl:0.###} {row.Unit}".TrimEnd()
                    : "—",
                CpText = FormatIndex(row.Cp),
                CpkText = FormatIndex(row.Cpk),
                PpText = FormatIndex(row.Pp),
                PpkText = FormatIndex(row.Ppk),
                SampleWarning = !row.EnoughSamples,
                SampleWarningText = row.EnoughSamples
                    ? string.Empty
                    : Loc.F("QaSampleWarn", "Only {0} samples; {1}+ recommended",
                        row.Count, QualityStatisticsService.RecommendedCapabilitySamples),
                SpecVersionKey = row.SpecVersionKey,
                LegacySpecOnly = row.LegacySpecOnly
            };

            if (index == null)
            {
                item.StatusText = Loc.T("QaCapUnknown", "—");
            }
            else if (index >= 1.33)
            {
                item.IsCapable = true;
                item.StatusText = Loc.T("QaCapGood", "Capable");
            }
            else if (index >= 1.0)
            {
                item.IsMarginal = true;
                item.StatusText = Loc.T("QaCapMarginal", "Marginal");
            }
            else
            {
                item.IsInsufficient = true;
                item.StatusText = Loc.T("QaCapBad", "Insufficient");
            }

            Capability.Add(item);
        }

        CapabilityCountText = Loc.F("QaCapabilityCount", "{0} item(s)", summary.Capability.Count);
        HasCapability = Capability.Count > 0;
    }

    private void ApplyDataHealth(QualityDataHealth health)
    {
        DataHealthMetrics.Clear();
        HasDataHealth = health.HasData;
        DataHealthHealthy = health.Status == QualityDataHealthStatus.Healthy;
        DataHealthWatch = health.Status == QualityDataHealthStatus.Watch;
        DataHealthCritical = health.Status == QualityDataHealthStatus.Critical;

        if (!health.HasData)
        {
            DataHealthScoreText = "—";
            DataHealthStatusText = Loc.T("QaDataHealthNoData", "No records");
            DataHealthSummaryText = string.Empty;
            return;
        }

        DataHealthScoreText = PercentText(health.ScorePercent);
        DataHealthStatusText = health.Status switch
        {
            QualityDataHealthStatus.Healthy => Loc.T("QaDataHealthHealthy", "Healthy"),
            QualityDataHealthStatus.Critical => Loc.T("QaDataHealthCritical", "Critical"),
            _ => Loc.T("QaDataHealthWatch", "Needs attention")
        };
        DataHealthSummaryText = Loc.F(
            "QaDataHealthSummary",
            "{0} record(s) checked · highlighted items are below the {1:0}% readiness threshold.",
            health.TotalRecords,
            QualityDataHealth.HealthyThresholdPercent);

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthTraceability", "SN traceability"),
            ValueText = PercentText(health.TraceabilityPercent),
            DetailText = Loc.F(
                "QaDataHealthTraceabilityDetail",
                "{0} of {1} traceable · {2} untraceable",
                health.TraceableRecords,
                health.TotalRecords,
                health.UntraceableRecords),
            NeedsAttention = health.TraceabilityPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthSnapshot", "Specification snapshot"),
            ValueText = PercentText(health.SnapshotPercent),
            DetailText = Loc.F(
                "QaDataHealthSnapshotDetail",
                "{0} valid · {1} missing · {2} invalid",
                health.ValidSnapshotRecords,
                health.MissingSnapshotRecords,
                health.InvalidSnapshotRecords),
            NeedsAttention = health.SnapshotPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthEnvironment", "Environment data"),
            ValueText = PercentText(health.EnvironmentPercent),
            DetailText = Loc.F(
                "QaDataHealthEnvironmentDetail",
                "{0} usable · {1} excluded",
                health.UsableEnvironmentRecords,
                health.ExcludedEnvironmentRecords),
            NeedsAttention = health.EnvironmentPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthNgLocation", "NG cause location"),
            ValueText = PercentText(health.NgLocationPercent),
            DetailText = health.NgRecords == 0
                ? Loc.T("QaDataHealthNoNgRecords", "No NG records in this range")
                : Loc.F(
                    "QaDataHealthNgLocationDetail",
                    "{0} located · {1} unidentified",
                    health.LocatedNgRecords,
                    health.UnlocatedNgRecords),
            NeedsAttention = health.NgLocationPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthCapabilitySamples", "Capability samples"),
            ValueText = PercentText(health.CapabilitySamplePercent),
            DetailText = health.CapabilitySeries == 0
                ? Loc.T("QaDataHealthNoCapabilitySeries", "No analyzable capability series")
                : Loc.F(
                    "QaDataHealthCapabilityDetail",
                    "{0} of {1} series have 30+ samples",
                    health.SufficientCapabilitySeries,
                    health.CapabilitySeries),
            NeedsAttention = health.CapabilitySeries == 0 || health.InsufficientCapabilitySeries > 0
        });
    }

    private void ApplyComparisons(QualityComparisonSummary comparisons)
    {
        Comparisons.Clear();
        ComparisonNote = Loc.T(
            "QaCompareNote",
            "Delta = current period minus the comparison; positive yield/Cpk and shorter takt are better.");

        var summary = _summary;
        HasComparisons = summary?.HasData == true;
        if (summary == null || !summary.HasData) return;

        var current = comparisons.Current.HasData
            ? comparisons.Current
            : BuildCurrentPeriodMetrics(summary);

        int rangeDays = (summary.To.Date - summary.From.Date).Days + 1;
        var previousFrom = summary.From.Date.AddDays(-rangeDays);
        var previousTo = summary.From.Date.AddDays(-1);
        var yearAgoFrom = summary.From.Date.AddYears(-1);
        var yearAgoTo = summary.To.Date.AddYears(-1);

        Comparisons.Add(CreateComparisonItem(
            Loc.T("QaComparePrevious", "Period over period"),
            FormatComparisonRange(comparisons.Previous, previousFrom, previousTo),
            current,
            comparisons.Previous.HasData,
            comparisons.Previous.Total,
            comparisons.Previous.HasData ? comparisons.Previous.YieldPercent : null,
            comparisons.Previous.WorstCpk,
            comparisons.Previous.AverageTaktSeconds,
            isBenchmark: false));

        Comparisons.Add(CreateComparisonItem(
            Loc.T("QaCompareYearAgo", "Year over year"),
            FormatComparisonRange(comparisons.YearAgo, yearAgoFrom, yearAgoTo),
            current,
            comparisons.YearAgo.HasData,
            comparisons.YearAgo.Total,
            comparisons.YearAgo.HasData ? comparisons.YearAgo.YieldPercent : null,
            comparisons.YearAgo.WorstCpk,
            comparisons.YearAgo.AverageTaktSeconds,
            isBenchmark: false));

        Comparisons.Add(CreateComparisonItem(
            Loc.T("QaCompareBenchmark", "Target benchmark"),
            Loc.F(
                "QaCompareBenchmarkRange",
                "Target yield {0:0.0}% · Cpk {1:0.00}",
                Math.Clamp(TargetYield, 0, 100),
                Math.Max(0, TargetCpk)),
            current,
            hasPeriodData: true,
            total: 0,
            yield: Math.Clamp(TargetYield, 0, 100),
            cpk: Math.Max(0, TargetCpk),
            averageTaktSeconds: null,
            isBenchmark: true));
    }

    private static QualityPeriodMetrics BuildCurrentPeriodMetrics(QualitySummary summary)
    {
        double? worstCpk = null;
        foreach (var row in summary.Capability)
        {
            double? index = row.Cpk ?? row.Ppk;
            if (!index.HasValue) continue;
            if (!worstCpk.HasValue || index.Value < worstCpk.Value)
                worstCpk = index.Value;
        }

        return new QualityPeriodMetrics(
            summary.From,
            summary.To,
            summary.Total,
            summary.Ok,
            summary.Ng,
            worstCpk,
            summary.Takt.SampleCount > 0 ? summary.Takt.AverageSeconds : null,
            summary.Capability.Count);
    }

    private static QualityComparisonItemView CreateComparisonItem(
        string title,
        string range,
        QualityPeriodMetrics current,
        bool hasPeriodData,
        int total,
        double? yield,
        double? cpk,
        double? averageTaktSeconds,
        bool isBenchmark)
    {
        double? yieldDelta = hasPeriodData && yield.HasValue
            ? Math.Round(current.YieldPercent - yield.Value, 1)
            : null;
        double? cpkDelta = cpk.HasValue && current.WorstCpk.HasValue
            ? Math.Round(current.WorstCpk.Value - cpk.Value, 3)
            : null;
        double? taktDelta = averageTaktSeconds.HasValue && current.AverageTaktSeconds.HasValue
            ? Math.Round(current.AverageTaktSeconds.Value - averageTaktSeconds.Value, 1)
            : null;

        return new QualityComparisonItemView
        {
            TitleText = title,
            RangeText = range,
            TotalText = isBenchmark || !hasPeriodData
                ? "—"
                : total.ToString(CultureInfo.InvariantCulture),
            YieldText = yield.HasValue
                ? PercentText(yield.Value)
                : "—",
            YieldDeltaText = FormatSignedDelta(yieldDelta, "+0.0;-0.0;0.0", " pt"),
            CpkText = cpk.HasValue
                ? cpk.Value.ToString("0.00", CultureInfo.InvariantCulture)
                : "—",
            CpkDeltaText = FormatSignedDelta(cpkDelta, "+0.00;-0.00;0.00", string.Empty),
            TaktText = averageTaktSeconds.HasValue
                ? FormatSeconds(averageTaktSeconds.Value)
                : "—",
            TaktDeltaText = FormatSignedDelta(taktDelta, "+0.0;-0.0;0.0", " s"),
            HasPeriodData = hasPeriodData,
            IsBenchmark = isBenchmark,
            YieldImproved = yieldDelta > 0.05,
            YieldDeclined = yieldDelta < -0.05,
            CpkImproved = cpkDelta > 0.005,
            CpkDeclined = cpkDelta < -0.005,
            TaktImproved = taktDelta < -0.05,
            TaktDeclined = taktDelta > 0.05
        };
    }

    private static string FormatComparisonRange(
        QualityPeriodMetrics period,
        DateTime fallbackFrom,
        DateTime fallbackTo)
    {
        var from = period.From == DateTime.MinValue ? fallbackFrom : period.From;
        var to = period.To == DateTime.MinValue ? fallbackTo : period.To;
        return $"{from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}";
    }

    private static string PercentText(double value)
        => value.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string FormatSignedDelta(
        double? value,
        string format,
        string suffix)
        => value.HasValue
            ? value.Value.ToString(format, CultureInfo.InvariantCulture) + suffix
            : "—";

    // ── 主动质量预警 ───────────────────────────────────────────────────────

    /// <summary>扫描当前区间并把结果铺到界面；notify 为真时给出轻提示。</summary>
    private async Task EvaluateAlertsAsync(QualityQuery query, bool notify)
    {
        if (_alertService == null)
        {
            ApplyAlerts(Array.Empty<QualityAlert>(), new QualityAlertSummary(0, 0, 0, 0));
            return;
        }

        QualityAlertScanResult result;
        try
        {
            result = await _alertService.EvaluateAsync(query);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality alert scan failed");
            ErrorText = Loc.F("QaAlertErrScan", "Quality alert scan failed: {0}", ex.Message);
            return;
        }

        var alerts = await _alertService.QueryAsync(new QualityAlertQuery(
            From: query.From,
            To: query.To,
            ModelName: string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            MaxRows: 200));
        var summary = await _alertService.GetSummaryAsync();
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
            LineNum: _summary.LineNum));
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
            ItemMustBeNg: true));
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
            LegacySpecOnly: item.LegacySpecOnly));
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
            ItemKey: string.IsNullOrEmpty(item.ItemKey) ? null : item.ItemKey));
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

        string user = _session is { IsAuthenticated: true } ? _session.UserName : "operator";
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

    partial void OnSelectedAlertChanged(AlertItemView? value) => _ = LoadAlertChartAsync(value);

    private async Task LoadAlertChartAsync(AlertItemView? item)
    {
        if (_alertService == null)
        {
            AlertChart = null;
            return;
        }

        if (item == null || string.IsNullOrEmpty(item.ItemKey))
        {
            AlertChart = null;
            AlertChartTitle = Loc.T("QaAlertChartTitleEmpty", "SPC control chart (X-MR)");
            AlertChartEmpty = Loc.T("QaAlertChartNoItem",
                "This alert is not an SPC deviation on a measurement item, so there is no control chart.");
            return;
        }

        try
        {
            var chart = await _alertService.BuildChartAsync(item.ModelName, item.ItemKey, FromDate.Date, ToDate.Date);
            AlertChartTitle = Loc.F("QaAlertChartTitle", "{0} · {1} control chart (X-MR)",
                item.ModelName, ItemLabel(item.ItemKey));
            AlertChart = chart;
            AlertChartEmpty = chart is { HasPoints: true }
                ? string.Empty
                : Loc.T("QaAlertChartEmpty", "Not enough data in the selected range to plot a control chart.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Build SPC control chart failed");
            AlertChart = null;
            AlertChartTitle = Loc.T("QaAlertChartTitleEmpty", "SPC control chart (X-MR)");
            AlertChartEmpty = Loc.F("QaAlertChartFailed", "Failed to build chart: {0}", ex.Message);
        }
    }

    private static string FormatIndex(double? value)
        => value.HasValue ? value.Value.ToString("0.00", CultureInfo.InvariantCulture) : "—";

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
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Max vacuum"),
        QualityStatisticsKeys.UnknownReason => Loc.T("QaItemUnknown", "Unidentified"),
        _ => key
    };

    // ── 导出 ───────────────────────────────────────────────────────────────

    [RelayCommand]
    private void ExportCsv()
    {
        if (_summary == null || !_summary.HasData)
        {
            UiNotifier.Info(Loc.T("QaExportEmpty", "There is nothing to export yet."));
            return;
        }

        try
        {
            string dir = Path.Combine(
                string.IsNullOrWhiteSpace(App.ExportDirectory)
                    ? Path.Combine(AppContext.BaseDirectory, "Exports")
                    : App.ExportDirectory,
                "Quality");
            Directory.CreateDirectory(dir);

            string path = Path.Combine(dir, $"Quality_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllText(path, BuildCsv(_summary, _alerts), new UTF8Encoding(true));

            UiNotifier.Success(Loc.F("QaExportDone", "Statistics exported: {0}", path));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Quality statistics export failed");
            UiNotifier.Error(Loc.F("QaExportFailed", "Export failed: {0}", ex.Message));
        }
    }

    private string BuildCsv(QualitySummary summary, IReadOnlyList<QualityAlert> alerts)
    {
        string totalLabel = Loc.T("QaKpiTotal", "Total tested");
        string okLabel = Loc.T("QaKpiOk", "OK");
        string ngLabel = Loc.T("QaKpiNg", "NG");
        string yieldLabel = Loc.T("QaKpiYield", "Yield");

        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("WinQuality", "Quality Statistics"));
        sb.AppendLine($"{Escape(Loc.T("CsvRange", "Range"))},{summary.From:yyyy-MM-dd},{summary.To:yyyy-MM-dd}");
        sb.AppendLine($"{Escape(Loc.T("QaModel", "Model"))},{Escape(summary.ModelName ?? Loc.T("QaAllModels", "All models"))}");
        sb.AppendLine($"{Escape(totalLabel)},{summary.Total},{Escape(okLabel)},{summary.Ok},{Escape(ngLabel)},{summary.Ng},{Escape(yieldLabel)},{summary.YieldPercent:0.0}%");
        sb.AppendLine();

        if (summary.DataHealth.HasData)
        {
            var health = summary.DataHealth;
            sb.AppendLine(Escape(Loc.T("QaDataHealthTitle", "Data quality health")));
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthScore", "Completeness score"))},{health.ScorePercent.ToString("0.0", CultureInfo.InvariantCulture)}%");
            sb.AppendLine($"{Escape(Loc.T("QaColStatus", "Status"))},{Escape(DataHealthStatusLabel(health.Status))}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthTraceability", "SN traceability"))},{health.TraceabilityPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.TraceableRecords}/{health.TotalRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthSnapshot", "Specification snapshot"))},{health.SnapshotPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.ValidSnapshotRecords}/{health.TotalRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthEnvironment", "Environment data"))},{health.EnvironmentPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.UsableEnvironmentRecords}/{health.TotalRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthNgLocation", "NG cause location"))},{health.NgLocationPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.LocatedNgRecords}/{health.NgRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthCapabilitySamples", "Capability samples"))},{health.CapabilitySamplePercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.SufficientCapabilitySeries}/{health.CapabilitySeries}");
            sb.AppendLine();
        }

        if (Comparisons.Count > 0)
        {
            sb.AppendLine(Escape(Loc.T("QaCompareTitle", "Period and benchmark comparison")));
            sb.AppendLine(string.Join(',', new[]
            {
                Loc.T("QaCompareDimension", "Comparison"),
                Loc.T("CsvRange", "Range"),
                Loc.T("QaCompareTotal", "Units"),
                Loc.T("QaKpiYield", "Yield"),
                Loc.T("QaCompareYieldDelta", "Delta yield"),
                Loc.T("QaCompareWorstCpk", "Worst Cpk"),
                Loc.T("QaCompareCpkDelta", "Delta Cpk"),
                Loc.T("QaKpiTakt", "Average takt"),
                Loc.T("QaCompareTaktDelta", "Delta takt")
            }.Select(Escape)));
            foreach (var row in Comparisons)
            {
                sb.Append(Escape(row.TitleText)).Append(',')
                  .Append(Escape(row.RangeText)).Append(',')
                  .Append(Escape(row.TotalText)).Append(',')
                  .Append(Escape(row.YieldText)).Append(',')
                  .Append(Escape(row.YieldDeltaText)).Append(',')
                  .Append(Escape(row.CpkText)).Append(',')
                  .Append(Escape(row.CpkDeltaText)).Append(',')
                  .Append(Escape(row.TaktText)).Append(',')
                  .Append(Escape(row.TaktDeltaText)).AppendLine();
            }
            sb.AppendLine();
        }

        sb.AppendLine($"{Escape(Loc.T("CsvGroup", "Group"))},{Escape(totalLabel)},{Escape(okLabel)},{Escape(ngLabel)},{Escape(yieldLabel)}%");
        foreach (var bucket in summary.Buckets)
        {
            sb.Append(Escape(bucket.Label)).Append(',')
              .Append(bucket.Total).Append(',')
              .Append(bucket.Ok).Append(',')
              .Append(bucket.Ng).Append(',')
              .Append(bucket.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture)).AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine($"{Escape(Loc.T("QaGrpNgPareto", "NG causes (Pareto)"))},{Escape(Loc.T("QaColCount", "Count"))},{Escape(Loc.T("QaColPercent", "Share"))},{Escape(Loc.T("QaColCumulative", "Cumulative"))}");
        foreach (var reason in summary.NgReasons)
        {
            sb.Append(Escape(ItemLabel(reason.Key))).Append(',')
              .Append(reason.Count).Append(',')
              .Append(reason.Percent.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
              .Append(reason.CumulativePercent.ToString("0.0", CultureInfo.InvariantCulture)).AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine(string.Join(',', new[]
        {
            Loc.T("QaColModel", "Model"),
            Loc.T("QaColSpec", "Spec version"),
            Loc.T("CsvSpecFrom", "Spec from"),
            Loc.T("QaColItem", "Item"),
            Loc.T("QaColSamples", "Samples"),
            Loc.T("QaColMean", "Mean"),
            Loc.T("QaColLimits", "Limits"),
            Loc.T("QaColCp", "Cp"),
            Loc.T("QaColCpk", "Cpk"),
            Loc.T("QaColPp", "Pp"),
            Loc.T("QaColPpk", "Ppk"),
            Loc.T("CsvLimitSource", "Limit source")
        }.Select(Escape)));
        foreach (var row in summary.Capability)
        {
            sb.Append(Escape(row.ModelName)).Append(',')
              .Append(row.SpecFrom?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(Escape(ItemLabel(row.ItemKey))).Append(',')
              .Append(row.Count).Append(',')
              .Append(row.Mean.ToString("0.####", CultureInfo.InvariantCulture)).Append(',')
              .Append(row.Lsl?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Usl?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Cp?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Cpk?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Pp?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Ppk?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(Escape(row.LimitsFromSnapshot
                  ? Loc.T("CsvSnapshot", "snapshot")
                  : Loc.T("CsvCurrentModel", "current model"))).AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine($"{Escape(Loc.T("CsvTaktAverage", "Average takt"))},{summary.Takt.AverageSeconds:0.0}");
        sb.AppendLine($"{Escape(Loc.T("CsvTaktMedian", "Takt median"))},{summary.Takt.MedianSeconds:0.0}");
        sb.AppendLine($"{Escape(Loc.T("CsvTaktP95", "Takt P95"))},{summary.Takt.P95Seconds:0.0}");
        sb.AppendLine($"{Escape(Loc.T("QaKpiUph", "Units per hour"))},{summary.Takt.UnitsPerHour:0.0}");
        sb.AppendLine($"{Escape(Loc.T("CsvLineStops", "Line stops"))},{summary.Takt.IdleCount}");
        sb.AppendLine($"{Escape(Loc.T("CsvLineStopSeconds", "Line stop seconds"))},{summary.Takt.IdleSeconds:0.0}");

        if (alerts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(string.Join(',', new[]
            {
                Loc.T("QaAlerts", "Alerts"),
                Loc.T("QaAlertColKind", "Kind"),
                Loc.T("QaAlertColRule", "Rule"),
                Loc.T("QaAlertColModel", "Model"),
                Loc.T("QaAlertColItem", "Item"),
                Loc.T("QaAlertColSeverity", "Severity"),
                Loc.T("QaAlertColStatus", "Status"),
                Loc.T("QaAlertColDetected", "Detected"),
                Loc.T("QaFrom", "From"),
                Loc.T("QaTo", "To"),
                Loc.T("QaColSamples", "Samples"),
                Loc.T("CsvViolations", "Violations"),
                Loc.T("CsvCl", "CL"),
                Loc.T("CsvUcl", "UCL"),
                Loc.T("CsvLcl", "LCL"),
                Loc.T("RptValue", "Value"),
                Loc.T("CsvBy", "By"),
                Loc.T("QaAlertDisposition", "Disposition")
            }.Select(Escape)));
            foreach (var alert in alerts)
            {
                sb.Append(Escape(KindLabel(alert.Kind))).Append(',')
                  .Append(Escape(RuleLabel(alert.RuleKey))).Append(',')
                  .Append(Escape(alert.ModelName)).Append(',')
                  .Append(Escape(string.IsNullOrEmpty(alert.ItemKey)
                      ? Loc.T("QaAlertWholeUnit", "Whole unit")
                      : ItemLabel(alert.ItemKey))).Append(',')
                  .Append(Escape(alert.Severity == QualityAlertSeverity.Critical
                      ? Loc.T("QaSeverityCritical", "Critical")
                      : Loc.T("QaSeverityWarning", "Warning"))).Append(',')
                  .Append(Escape(StatusLabel(alert.Status))).Append(',')
                  .Append(alert.DetectedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(alert.WindowStart.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(alert.WindowEnd.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(alert.SampleCount).Append(',')
                  .Append(alert.ViolationCount).Append(',')
                  .Append(alert.CenterLine?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(alert.Ucl?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(alert.Lcl?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(alert.Value?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(Escape(string.IsNullOrEmpty(alert.AcknowledgedBy) ? alert.ResolvedBy : alert.AcknowledgedBy)).Append(',')
                  .Append(Escape(alert.Disposition)).AppendLine();
            }
        }

        return sb.ToString();
    }

    private static string DataHealthStatusLabel(QualityDataHealthStatus status) => status switch
    {
        QualityDataHealthStatus.Healthy => Loc.T("QaDataHealthHealthy", "Healthy"),
        QualityDataHealthStatus.Critical => Loc.T("QaDataHealthCritical", "Critical"),
        QualityDataHealthStatus.NoData => Loc.T("QaDataHealthNoData", "No records"),
        _ => Loc.T("QaDataHealthWatch", "Needs attention")
    };

    private static string Escape(string? value)
    {
        string text = value ?? string.Empty;
        if (!text.Contains(',') && !text.Contains('"') && !text.Contains('\n')) return text;
        return '"' + text.Replace("\"", "\"\"") + '"';
    }

    // ── 联动 ───────────────────────────────────────────────────────────────

    partial void OnFromDateChanged(DateTime value) => TriggerRefresh();

    partial void OnToDateChanged(DateTime value) => TriggerRefresh();

    partial void OnSelectedGroupChanged(QualityOption<QualityGroupBy>? value) => TriggerRefresh();

    partial void OnSelectedModelChanged(QualityOption<string>? value) => TriggerRefresh();

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == 3) _ = EnsureInsightsAsync();
        if (value == 4) _ = EnsureAdvancedAsync();
    }

    private async Task EnsureInsightsAsync()
    {
        if (Insights == null) return;

        try
        {
            await Insights.EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality insight load failed");
        }
    }

    private async Task EnsureAdvancedAsync()
    {
        if (Advanced == null) return;

        try
        {
            await Advanced.EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality advanced analysis load failed");
        }
    }

    partial void OnTargetYieldChanged(double value)
    {
        // 目标基准只影响展示，不需要重新查库
        if (_summary == null) return;
        ApplyBuckets(_summary);
        ApplyComparisons(_summary.Comparisons);
    }

    partial void OnTargetCpkChanged(double value)
    {
        if (_summary != null) ApplyComparisons(_summary.Comparisons);
    }

    private void TriggerRefresh()
    {
        if (!_ready) return;
        _ = RefreshAsync();
    }

    public void Dispose()
    {
        App.LanguageChanged -= OnLanguageChanged;
    }
}
