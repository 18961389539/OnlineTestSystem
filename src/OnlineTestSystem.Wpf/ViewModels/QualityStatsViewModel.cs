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
    private Func<QualityDrilldownRequest, Task>? _drilldownRequested;

    /// <summary>由主窗口接入历史页；VM 只负责产出筛选条件，不直接依赖页面。</summary>
    public Func<QualityDrilldownRequest, Task>? DrilldownRequested
    {
        get => _drilldownRequested;
        set
        {
            _drilldownRequested = value;
            // 子视图模型（SPC 过程监控）的异常点/趋势预警下钻共用同一入口。
            if (Spc != null) Spc.DrilldownRequested = value;
        }
    }

    public ObservableCollection<QualityBucketItem> Buckets { get; } = new();
    public ObservableCollection<NgReasonItemView> NgReasons { get; } = new();
    public ObservableCollection<CapabilityItemView> Capability { get; } = new();
    public ObservableCollection<AlertItemView> Alerts { get; } = new();
    public ObservableCollection<QualityDataHealthMetricItem> DataHealthMetrics { get; } = new();
    public ObservableCollection<QualityComparisonItemView> Comparisons { get; } = new();
    public ObservableCollection<QualityOption<QualityGroupBy>> GroupOptions { get; } = new();
    public ObservableCollection<QualityOption<string>> ModelOptions { get; } = new();
    public ObservableCollection<QualityOption<string>> StandardOptions { get; } = new();

    [ObservableProperty] private DateTime _fromDate = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime _toDate = DateTime.Today;
    [ObservableProperty] private QualityOption<QualityGroupBy>? _selectedGroup;
    [ObservableProperty] private QualityOption<string>? _selectedModel;
    [ObservableProperty] private QualityOption<string>? _selectedStandard;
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

    /// <summary>
    /// KPI 卡片用的紧凑写法（5:52 / 1:05:20）。卡片只有 186px，"
    /// 5 min 52 s" 放不下，换行又会把单位挤成孤字。
    /// </summary>
    [ObservableProperty] private string _taktAverageCompactText = "—";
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

    /// <summary>“SPC 过程监控”标签的视图模型；未注入服务时为 null（单元测试/设计器）。</summary>
    public QualitySpcViewModel? Spc { get; }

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
        QualityAdvancedAnalysisService? advancedService = null,
        QualitySpcService? spcService = null)
    {
        _repo = repo;
        _service = service;
        _alertService = alertService;
        _session = session;
        _audit = audit;
        Insights = insightService != null ? new QualityInsightsViewModel(insightService) : null;
        Advanced = advancedService != null ? new QualityAdvancedViewModel(advancedService) : null;
        Spc = spcService != null ? new QualitySpcViewModel(spcService) : null;

        RebuildGroupOptions();
        SelectedGroup = GroupOptions.FirstOrDefault(x => x.Value == QualityGroupBy.Day) ?? GroupOptions.FirstOrDefault();
        RebuildStandardOptions();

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
        RebuildStandardOptions();
        if (_summary != null) ApplySummary(_summary);
        ApplyAlerts(_alerts, _alertSummary);
        Insights?.RefreshLocalizedText();
        Advanced?.RefreshLocalizedText();
        Spc?.RefreshLocalizedText();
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

    private void RebuildStandardOptions()
    {
        string current = SelectedStandard?.Value ?? string.Empty;
        StandardOptions.Clear();
        StandardOptions.Add(new QualityOption<string>(string.Empty, Loc.T("StandardFilterAll", "All standards")));
        StandardOptions.Add(new QualityOption<string>("CN", Loc.T("StandardCN", "CN (GB/T 20291.1)")));
        StandardOptions.Add(new QualityOption<string>("EU", Loc.T("StandardEU", "EU (EN 60312-1 / EN IEC 62885-2)")));
        StandardOptions.Add(new QualityOption<string>("US", Loc.T("StandardUS", "US (ASTM F558)")));
        SelectedStandard = StandardOptions.FirstOrDefault(
            x => string.Equals(x.Value, current, StringComparison.OrdinalIgnoreCase)) ?? StandardOptions.FirstOrDefault();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (ToDate.Date < FromDate.Date)
        {
            ErrorText = Loc.T("QaErrRange", "The end date cannot be earlier than the start date.");
            return;
        }

        // 新查询立即取消/作废旧查询：每层结果落地前校验版本，旧查询即使晚返回也不会覆盖新结果。
        CancelRefresh();
        int version = ++_refreshVersion;
        var cts = new CancellationTokenSource();
        _refreshCts = cts;
        var token = cts.Token;
        var query = BuildQuery();
        _currentQuery = query;
        _capabilityLoaded = false;
        _comparisonLoaded = false;
        IsBusy = true;
        ErrorText = string.Empty;

        try
        {
            // 第一层：概览（总数 / OK / NG / 良率）立即返回并显示，不等待明细/Cpk/对比。
            var overview = await _service.GetQualityOverviewAsync(query, ct: token);
            if (!IsCurrentRefresh(version)) return;
            ApplyOverview(overview);
            _appliedOverviewVersion = version;

            // 第二层（趋势）、第三层（NG 原因/节拍）与数据健康并行加载，各自完成即刷新界面。
            var trendTask = _service.GetQualityTrendAsync(query, ct: token);
            var ngTask = _service.GetNgAnalysisAsync(query, ct: token);
            var healthTask = _service.GetDataHealthAsync(query, ct: token);

            var trend = await trendTask;
            if (!IsCurrentRefresh(version)) return;
            ApplyTrend(trend);

            var ng = await ngTask;
            if (!IsCurrentRefresh(version)) return;
            ApplyNgAnalysis(ng);

            var health = await healthTask;
            if (!IsCurrentRefresh(version)) return;
            ApplyDataHealthLayer(health);

            // 主动预警：每次刷新顺带扫描当前区间；旧查询结果不得回写新查询界面。
            await EvaluateAlertsAsync(
                query, notify: false, ct: token, isCurrent: () => IsCurrentRefresh(version));
            if (!IsCurrentRefresh(version)) return;

            // 深入分析/专项分析/SPC 都是懒加载的：条件变化只标脏，用户停留在对应标签时才重新计算。
            Insights?.Invalidate(query);
            Advanced?.Invalidate(query);
            Spc?.Invalidate(query);
            if (SelectedTabIndex == 2) await EnsureCapabilityAsync();
            if (SelectedTabIndex == 3) await EnsureInsightsAsync();
            if (SelectedTabIndex == 4) await EnsureAdvancedAsync();
            if (SelectedTabIndex == 5) await EnsureSpcAsync();
        }
        catch (OperationCanceledException)
        {
            // 被更新的查询取消：忽略旧查询，不显示错误。
        }
        catch (Exception ex)
        {
            if (!IsCurrentRefresh(version)) return;
            Log.Error(ex, "Quality statistics refresh failed");
            ErrorText = Loc.F("QaErrRefresh", "Statistics failed: {0}", ex.Message);
        }
        finally
        {
            if (IsCurrentRefresh(version))
                IsBusy = false;
        }
    }

    private QualityQuery BuildQuery() => new(
        From: FromDate.Date,
        To: ToDate.Date,
        ModelName: string.IsNullOrWhiteSpace(SelectedModel?.Value) ? null : SelectedModel!.Value,
        LineNum: null,
        GroupBy: SelectedGroup?.Value ?? QualityGroupBy.Day,
        Standard: string.IsNullOrWhiteSpace(SelectedStandard?.Value) ? null : SelectedStandard!.Value);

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
}
