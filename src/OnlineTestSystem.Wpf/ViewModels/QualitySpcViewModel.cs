using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>SPC 分组选项（机型 × 标准 × 配方版本）。</summary>
public sealed class SpcGroupOption
{
    public string GroupKey { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string Standard { get; init; } = string.Empty;
    public string SpecVersionKey { get; init; } = string.Empty;
    public string VersionLabel { get; init; } = string.Empty;
    public string DisplayText { get; init; } = string.Empty;
    public SpcGroupAnalysis Group { get; init; } = null!;
}

/// <summary>SPC 测量项选项。</summary>
public sealed class SpcItemOption
{
    public string ItemKey { get; init; } = string.Empty;
    public string DisplayText { get; init; } = string.Empty;
    public SpcItemAnalysis Item { get; init; } = null!;
}

/// <summary>质量趋势预警卡片的一行。</summary>
public sealed class SpcWarningItem
{
    public SpcTrendWarning Source { get; init; } = null!;
    public string Text { get; init; } = string.Empty;
    public string ScopeText { get; init; } = string.Empty;
    public string MetricText { get; init; } = string.Empty;
}

/// <summary>异常点列表的一行（对应一条原始测试记录）。</summary>
public sealed class SpcViolationItem
{
    public SpcViolation Source { get; init; } = null!;
    public string ChartText { get; init; } = string.Empty;
    public string RuleText { get; init; } = string.Empty;
    public string TimeText { get; init; } = string.Empty;
    public string ValueText { get; init; } = string.Empty;
    public string LimitText { get; init; } = string.Empty;
    public string RecordId { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public bool IsCritical { get; init; }
}

/// <summary>相关性一行。</summary>
public sealed class SpcCorrelationItem
{
    public string PairText { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string RText { get; init; } = string.Empty;
    public string PText { get; init; } = string.Empty;
    public string StrengthText { get; init; } = string.Empty;
    public bool NeedsAttention { get; init; }
}

/// <summary>班次对比一行。</summary>
public sealed class SpcShiftRowItem
{
    public string ShiftText { get; init; } = string.Empty;
    public string TotalText { get; init; } = string.Empty;
    public string YieldText { get; init; } = string.Empty;
    public string ItemsText { get; init; } = string.Empty;
}

/// <summary>班次均值差异一行。</summary>
public sealed class SpcShiftDeltaItem
{
    public string LabelText { get; init; } = string.Empty;
    public string DayText { get; init; } = string.Empty;
    public string NightText { get; init; } = string.Empty;
    public string DeltaText { get; init; } = string.Empty;
    public bool IsLarge { get; init; }
}

/// <summary>分组 NG Pareto 一行。</summary>
public sealed class SpcParetoItem
{
    public string Label { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    public string CumulativeText { get; init; } = string.Empty;
}

/// <summary>
/// “SPC 过程监控”标签的独立视图模型：按父页面查询条件懒加载。
/// 展示 I-MR / X̄-R / EWMA / CUSUM 控制图、Cp/Cpk、Pp/Ppk、正态性、
/// 相关性、班次对比、分组 Pareto 与质量趋势预警；每个异常点可下钻到原始记录。
/// </summary>
public partial class QualitySpcViewModel : ObservableObject
{
    private readonly QualitySpcService _service;
    private QualityQuery? _query;
    private SpcReport? _report;
    private bool _loaded;
    private int _loadVersion;
    private Task _loadTask = Task.CompletedTask;
    private int _loadTaskVersion = -1;
    private CancellationTokenSource? _loadCts;
    private bool _suppressSelection;

    public ObservableCollection<SpcGroupOption> Groups { get; } = new();
    public ObservableCollection<SpcItemOption> Items { get; } = new();
    public ObservableCollection<SpcWarningItem> TrendWarnings { get; } = new();
    public ObservableCollection<SpcViolationItem> Violations { get; } = new();
    public ObservableCollection<SpcCorrelationItem> Correlations { get; } = new();
    public ObservableCollection<SpcShiftRowItem> ShiftRows { get; } = new();
    public ObservableCollection<SpcShiftDeltaItem> ShiftDeltas { get; } = new();
    public ObservableCollection<SpcParetoItem> Pareto { get; } = new();

    /// <summary>由主窗口接入历史页；VM 只产出筛选条件，不直接依赖页面。</summary>
    public Func<QualityDrilldownRequest, Task>? DrilldownRequested { get; set; }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = string.Empty;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private string _emptyHint = string.Empty;
    [ObservableProperty] private string _errorText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    [ObservableProperty] private string _scopeText = string.Empty;
    [ObservableProperty] private string _scopeHint = string.Empty;

    // ── 趋势预警 ────────────────────────────────────────────────────────────
    [ObservableProperty] private bool _hasWarnings;
    [ObservableProperty] private string _warningCountText = string.Empty;
    [ObservableProperty] private string _warningHint = string.Empty;
    [ObservableProperty] private string _warningEmptyText = string.Empty;

    // ── 分组与选择 ──────────────────────────────────────────────────────────
    [ObservableProperty] private SpcGroupOption? _selectedGroup;
    [ObservableProperty] private SpcItemOption? _selectedItem;
    [ObservableProperty] private string _groupSummaryText = string.Empty;
    [ObservableProperty] private bool _hasItem;
    [ObservableProperty] private string _itemEmptyText = string.Empty;

    // ── 能力 / 正态性 ───────────────────────────────────────────────────────
    [ObservableProperty] private bool _hasSampleWarning;
    [ObservableProperty] private string _sampleWarningText = string.Empty;
    [ObservableProperty] private string _capabilityText = string.Empty;
    [ObservableProperty] private string _specLimitText = string.Empty;
    [ObservableProperty] private string _controlLimitText = string.Empty;
    [ObservableProperty] private string _sigmaText = string.Empty;
    [ObservableProperty] private string _normalityText = string.Empty;
    [ObservableProperty] private bool _normalityAttention;

    // ── 控制图 ──────────────────────────────────────────────────────────────
    [ObservableProperty] private string _chartHeadingText = string.Empty;
    [ObservableProperty] private string _chartLegendText = string.Empty;
    [ObservableProperty] private double? _selectedLsl;
    [ObservableProperty] private double? _selectedUsl;

    [ObservableProperty] private SpcControlSeries? _iSeries;
    [ObservableProperty] private SpcControlSeries? _mrSeries;
    [ObservableProperty] private SpcControlSeries? _xbarSeries;
    [ObservableProperty] private SpcControlSeries? _rangeSeries;
    [ObservableProperty] private SpcControlSeries? _ewmaSeries;
    [ObservableProperty] private SpcControlSeries? _cusumSeries;
    [ObservableProperty] private bool _hasXbarCharts;

    [ObservableProperty] private string _individualHint = string.Empty;
    [ObservableProperty] private string _xbarHint = string.Empty;
    [ObservableProperty] private string _ewmaHint = string.Empty;
    [ObservableProperty] private string _cusumHint = string.Empty;
    [ObservableProperty] private bool _hasIndividualHint;
    [ObservableProperty] private bool _hasXbarHint;
    [ObservableProperty] private bool _hasChartSampleHint;

    // ── 异常点 ──────────────────────────────────────────────────────────────
    [ObservableProperty] private bool _hasViolations;
    [ObservableProperty] private bool _hasViolationOverflow;
    [ObservableProperty] private string _violationCountText = string.Empty;
    [ObservableProperty] private string _violationHint = string.Empty;
    [ObservableProperty] private string _violationEmptyText = string.Empty;

    // ── 相关性 / 班次 / Pareto ──────────────────────────────────────────────
    [ObservableProperty] private bool _hasCorrelations;
    [ObservableProperty] private string _correlationHint = string.Empty;
    [ObservableProperty] private bool _hasShifts;
    [ObservableProperty] private string _shiftHint = string.Empty;
    [ObservableProperty] private string _shiftDeltaTitle = string.Empty;
    [ObservableProperty] private bool _hasShiftDeltas;
    [ObservableProperty] private bool _hasPareto;
    [ObservableProperty] private string _paretoHint = string.Empty;
    [ObservableProperty] private string _paretoEmptyText = string.Empty;

    public QualitySpcViewModel(QualitySpcService service)
    {
        _service = service;
        ApplyStaticTexts();
    }

    private void ApplyStaticTexts()
    {
        BusyText = Loc.T("QaSpcBusy", "Computing SPC process monitoring...");
        EmptyHint = Loc.T("QaSpcEmptyHint", "No formal process records are available in the selected range.");
        ScopeHint = Loc.T(
            "QaSpcScopeHint",
            "Only formal process data feeds control limits and capability. Spec limits LSL/USL come from the recipe snapshot; statistical control limits UCL/LCL come from process variation. They are not interchangeable.");
        WarningHint = Loc.T(
            "QaSpcWarnHint",
            "Raised when the recent mean drifts while still within spec, so the cause can be checked before units fail.");
        WarningEmptyText = Loc.T("QaSpcWarnNone", "No trend drift warnings in the selected range.");
        ItemEmptyText = Loc.T("QaSpcNoItems", "This group has no measurement item with at least two samples.");
        ChartLegendText = Loc.T(
            "QaSpcChartLegend",
            "Control limits (UCL/CL/LCL, process variation) vs. spec limits (USL/LSL, judgment).");
        ViolationHint = Loc.T(
            "QaSpcViolationHint",
            "Each anomaly point maps to a raw test record; use View raw record to open that exact record in History.");
        ViolationEmptyText = Loc.T("QaSpcViolationNone", "No anomaly points for this group and item.");
        CorrelationHint = Loc.T(
            "QaSpcCorrHint",
            "Pearson correlation (power, vacuum, flow, current); p-value approximated via Fisher z. |r| ≥ 0.7 with p < 0.05 is highlighted.");
        ShiftHint = Loc.T(
            "QaSpcShiftHint",
            "Shifts use the default split (08:00 start, 12 h per shift); deltas are night minus day, as % of spec width.");
        ShiftDeltaTitle = Loc.T("QaSpcShiftDeltaTitle", "Shift difference (night − day)");
        ParetoHint = Loc.T("QaSpcParetoHint", "NG causes inside this group; one unit with several failed items counts once per item.");
        ParetoEmptyText = Loc.T("QaSpcParetoNone", "No NG records in this group.");
    }

    /// <summary>筛选条件变化后调用：作废旧查询并取消仍在运行的分析，下次进入标签时按最新条件重载。</summary>
    public void Invalidate(QualityQuery query)
    {
        _query = query;
        _loaded = false;
        _loadVersion++;
        CancelLoad();
    }

    /// <summary>进入“SPC 过程监控”标签时调用；已加载且条件未变时直接复用，进行中的查询复用同一任务。</summary>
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
            var report = await _service.BuildAsync(query, ct: cts.Token);
            if (version != _loadVersion) return;

            ApplyReport(report);
            _loaded = true;
        }
        catch (OperationCanceledException)
        {
            // 取消不视为错误：新条件会启动新的加载任务。
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;

            Log.Error(ex, "Quality SPC analysis failed");
            ErrorText = Loc.F("QaSpcError", "SPC analysis failed: {0}", ex.Message);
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
        ApplyStaticTexts();
        if (_report != null) ApplyReport(_report);
    }

    // ── 数据落地 ────────────────────────────────────────────────────────────

    private void ApplyReport(SpcReport report)
    {
        _report = report;

        ScopeText = Loc.F(
            "QaSpcScope",
            "Formal samples {0} · excluded: simulation {1} / equipment anomaly {2} / invalid {3}",
            report.Scope.FormalRecords,
            report.Scope.ExcludedSimulation,
            report.Scope.ExcludedEquipment,
            report.Scope.ExcludedInvalid);

        HasData = report.HasData;
        if (!report.HasData)
        {
            EmptyHint = report.Scope.TotalRecords > 0
                ? Loc.F(
                    "QaSpcEmptyAllExcluded",
                    "All {0} records in range were excluded (simulation {1} / equipment anomaly {2} / invalid {3}); no formal process data.",
                    report.Scope.TotalRecords,
                    report.Scope.ExcludedSimulation,
                    report.Scope.ExcludedEquipment,
                    report.Scope.ExcludedInvalid)
                : Loc.T("QaSpcEmptyHint", "No formal process records are available in the selected range.");
            ClearSelection();
            TrendWarnings.Clear();
            HasWarnings = false;
            WarningCountText = string.Empty;
            return;
        }

        ApplyWarnings(report.TrendWarnings);

        string? previousGroupKey = SelectedGroup?.GroupKey;
        string? previousItemKey = SelectedItem?.ItemKey;

        _suppressSelection = true;
        Groups.Clear();
        foreach (var group in report.Groups)
        {
            Groups.Add(new SpcGroupOption
            {
                GroupKey = group.GroupKey,
                ModelName = group.ModelName,
                Standard = group.Standard,
                SpecVersionKey = group.SpecVersionKey,
                VersionLabel = group.VersionLabel,
                DisplayText = Loc.F(
                    "QaSpcGroupOption",
                    "{0} · {1} · {2} · {3} pcs",
                    string.IsNullOrWhiteSpace(group.ModelName) ? "—" : group.ModelName,
                    group.Standard,
                    group.VersionLabel,
                    group.RecordCount),
                Group = group
            });
        }
        SelectedGroup = Groups.FirstOrDefault(x => x.GroupKey == previousGroupKey) ?? Groups.FirstOrDefault();
        _suppressSelection = false;

        RebuildItems(previousItemKey);
    }

    private void ApplyWarnings(IReadOnlyList<SpcTrendWarning> warnings)
    {
        TrendWarnings.Clear();
        foreach (var warning in warnings)
            TrendWarnings.Add(CreateWarningItem(warning));
        HasWarnings = TrendWarnings.Count > 0;
        WarningCountText = HasWarnings
            ? Loc.F("QaSpcWarnCount", "{0} warning(s)", TrendWarnings.Count)
            : string.Empty;
    }

    private static SpcWarningItem CreateWarningItem(SpcTrendWarning warning)
    {
        string direction = warning.IsDecreasing
            ? Loc.T("QaSpcWarnDown", "decrease")
            : Loc.T("QaSpcWarnUp", "increase");
        string action = Loc.T(warning.SuggestedActionKey, Loc.T("QaSpcCauseGeneric", "check the related test path and fixture"));
        string scope = Loc.F(
            "QaSpcWarnScope",
            "{0} · {1} · {2} · recent {3} / baseline {4}",
            string.IsNullOrWhiteSpace(warning.ModelName) ? "—" : warning.ModelName,
            warning.Standard,
            warning.VersionLabel,
            warning.RecentCount,
            warning.BaselineCount);

        string text = Loc.F(
            "QaSpcWarnText",
            "Average {1} over the last {0} units keeps {2}: still within spec, but {3:0.0}% {2} vs. the historical stable batch ({4} → {5} {6}). Suggested action: {7}.",
            warning.RecentCount,
            ItemLabel(warning.ItemKey),
            direction,
            Math.Abs(warning.DeltaPercent),
            warning.BaselineMean,
            warning.RecentMean,
            warning.Unit,
            action);

        string metric = string.Format(
            CultureInfo.InvariantCulture,
            "{0:0.###} → {1:0.###} {2} · Δ {3:+0.0;-0.0}%",
            warning.BaselineMean,
            warning.RecentMean,
            warning.Unit,
            warning.DeltaPercent);

        return new SpcWarningItem
        {
            Source = warning,
            Text = text,
            ScopeText = scope,
            MetricText = metric
        };
    }

    private void RebuildItems(string? preferredItemKey)
    {
        var group = SelectedGroup?.Group;
        _suppressSelection = true;
        Items.Clear();
        if (group != null)
        {
            foreach (var item in group.Items)
            {
                Items.Add(new SpcItemOption
                {
                    ItemKey = item.ItemKey,
                    DisplayText = Loc.F("QaSpcItemOption", "{0} · {1} pcs", ItemLabel(item.ItemKey), item.SampleCount),
                    Item = item
                });
            }
        }
        SelectedItem = Items.FirstOrDefault(x => x.ItemKey == preferredItemKey) ?? Items.FirstOrDefault();
        _suppressSelection = false;

        ApplyGroup();
        ApplyItem();
    }

    partial void OnSelectedGroupChanged(SpcGroupOption? value)
    {
        if (_suppressSelection) return;
        RebuildItems(null);
    }

    partial void OnSelectedItemChanged(SpcItemOption? value)
    {
        if (_suppressSelection) return;
        ApplyItem();
    }

    private void ApplyGroup()
    {
        var group = SelectedGroup?.Group;
        if (group == null)
        {
            GroupSummaryText = string.Empty;
            Correlations.Clear();
            ShiftRows.Clear();
            ShiftDeltas.Clear();
            Pareto.Clear();
            HasCorrelations = false;
            HasShifts = false;
            HasShiftDeltas = false;
            HasPareto = false;
            return;
        }

        GroupSummaryText = Loc.F(
            "QaSpcGroupSummary",
            "Model {0} · standard {1} · recipe version {2} · from {3:yyyy-MM-dd HH:mm} · {4} pcs · NG {5}",
            string.IsNullOrWhiteSpace(group.ModelName) ? "—" : group.ModelName,
            group.Standard,
            group.VersionLabel,
            group.SpecFrom,
            group.RecordCount,
            group.NgCount);

        ApplyCorrelations(group.Correlations);
        ApplyShifts(group.Shifts);
        ApplyPareto(group.NgReasons);
    }

    private void ApplyCorrelations(IReadOnlyList<SpcCorrelationRow> rows)
    {
        Correlations.Clear();
        foreach (var row in rows)
        {
            double? r = row.PearsonR;
            double? p = row.PValue;
            string strength;
            bool attention = false;

            if (!row.HasEnoughSamples || !r.HasValue)
            {
                strength = Loc.F(
                    "QaSpcCorrLowSample",
                    "Not enough paired samples (n={0}, {1}+ recommended)",
                    row.SampleCount,
                    row.MinSamples);
            }
            else if (!p.HasValue || p.Value >= 0.05)
            {
                strength = Loc.T("QaSpcCorrNone", "No significant correlation");
            }
            else
            {
                double abs = Math.Abs(r.Value);
                bool positive = r.Value >= 0;
                if (abs >= 0.7)
                {
                    strength = positive
                        ? Loc.T("QaSpcCorrStrongPos", "Strong positive")
                        : Loc.T("QaSpcCorrStrongNeg", "Strong negative");
                    attention = true;
                }
                else if (abs >= 0.4)
                {
                    strength = positive
                        ? Loc.T("QaSpcCorrModeratePos", "Moderate positive")
                        : Loc.T("QaSpcCorrModerateNeg", "Moderate negative");
                }
                else if (abs >= 0.2)
                {
                    strength = positive
                        ? Loc.T("QaSpcCorrWeakPos", "Weak positive")
                        : Loc.T("QaSpcCorrWeakNeg", "Weak negative");
                }
                else
                {
                    strength = Loc.T("QaSpcCorrNone", "No significant correlation");
                }
            }

            Correlations.Add(new SpcCorrelationItem
            {
                PairText = Loc.F("QaSpcCorrPair", "{0} ↔ {1}", ItemLabel(row.ItemA), ItemLabel(row.ItemB)),
                CountText = Loc.F("QaSpcCorrCount", "n={0}", row.SampleCount),
                RText = r.HasValue ? r.Value.ToString("0.000", CultureInfo.InvariantCulture) : "—",
                PText = p.HasValue ? p.Value.ToString("0.000", CultureInfo.InvariantCulture) : "—",
                StrengthText = strength,
                NeedsAttention = attention
            });
        }
        HasCorrelations = Correlations.Count > 0;
    }

    private void ApplyShifts(SpcShiftComparison shifts)
    {
        ShiftRows.Clear();
        ShiftDeltas.Clear();
        foreach (var row in shifts.Rows)
        {
            string shiftText = row.ShiftKey switch
            {
                "Day" => Loc.T("QaSpcShiftDay", "Day"),
                "Night" => Loc.T("QaSpcShiftNight", "Night"),
                _ => Loc.F("QaSpcShiftN", "Shift {0}", row.ShiftKey)
            };

            var parts = row.Items
                .Select(x => string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} {1:0.###}",
                    ItemLabel(x.ItemKey),
                    x.Mean ?? 0))
                .ToList();

            ShiftRows.Add(new SpcShiftRowItem
            {
                ShiftText = shiftText,
                TotalText = row.Total.ToString(CultureInfo.InvariantCulture),
                YieldText = Loc.F("QaSpcShiftYield", "{0:0.0}% · NG {1}", row.YieldPercent, row.Ng),
                ItemsText = string.Join(" · ", parts)
            });
        }

        foreach (var delta in shifts.Deltas)
        {
            if (!delta.DayMean.HasValue && !delta.NightMean.HasValue) continue;
            string deltaText = delta.DayMean.HasValue && delta.NightMean.HasValue
                ? delta.DeltaPercentOfWidth.HasValue
                    ? Loc.F("QaSpcShiftDeltaValue", "{0:+0.0;-0.0}% of width", delta.DeltaPercentOfWidth.Value)
                    : string.Format(CultureInfo.InvariantCulture, "{0:+0.###;-0.###}", delta.NightMean!.Value - delta.DayMean!.Value)
                : "—";
            ShiftDeltas.Add(new SpcShiftDeltaItem
            {
                LabelText = ItemLabel(delta.ItemKey),
                DayText = delta.DayMean.HasValue
                    ? delta.DayMean.Value.ToString("0.###", CultureInfo.InvariantCulture)
                    : "—",
                NightText = delta.NightMean.HasValue
                    ? delta.NightMean.Value.ToString("0.###", CultureInfo.InvariantCulture)
                    : "—",
                DeltaText = deltaText,
                IsLarge = delta.DeltaPercentOfWidth.HasValue && Math.Abs(delta.DeltaPercentOfWidth.Value) >= 5.0
            });
        }

        HasShifts = ShiftRows.Any(x => !string.IsNullOrEmpty(x.TotalText));
        HasShiftDeltas = ShiftDeltas.Count > 0;
    }

    private void ApplyPareto(IReadOnlyList<SpcParetoRow> rows)
    {
        Pareto.Clear();
        foreach (var row in rows)
        {
            Pareto.Add(new SpcParetoItem
            {
                Label = ItemLabel(row.Key),
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                PercentText = row.Percent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                CumulativeText = row.CumulativePercent.ToString("0.0", CultureInfo.InvariantCulture) + "%"
            });
        }
        HasPareto = Pareto.Count > 0;
    }

    private void ClearSelection()
    {
        _suppressSelection = true;
        Groups.Clear();
        Items.Clear();
        Violations.Clear();
        Correlations.Clear();
        ShiftRows.Clear();
        ShiftDeltas.Clear();
        Pareto.Clear();
        SelectedGroup = null;
        SelectedItem = null;
        _suppressSelection = false;

        HasItem = false;
        HasViolations = false;
        HasViolationOverflow = false;
        HasCorrelations = false;
        HasShifts = false;
        HasShiftDeltas = false;
        HasPareto = false;
        HasXbarCharts = false;
        SelectedLsl = null;
        SelectedUsl = null;
        ISeries = MrSeries = XbarSeries = RangeSeries = EwmaSeries = CusumSeries = null;
        GroupSummaryText = string.Empty;
        SampleWarningText = string.Empty;
        CapabilityText = string.Empty;
        SpecLimitText = string.Empty;
        ControlLimitText = string.Empty;
        SigmaText = string.Empty;
        NormalityText = string.Empty;
        ChartHeadingText = string.Empty;
        IndividualHint = XbarHint = EwmaHint = CusumHint = string.Empty;
        HasIndividualHint = false;
        HasXbarHint = false;
        HasChartSampleHint = false;
    }

    private void ApplyItem()
    {
        var option = SelectedItem;
        if (option == null)
        {
            HasItem = false;
            HasViolations = false;
            HasViolationOverflow = false;
            HasXbarCharts = false;
            Violations.Clear();
            ISeries = MrSeries = XbarSeries = RangeSeries = EwmaSeries = CusumSeries = null;
            SampleWarningText = string.Empty;
            CapabilityText = SpecLimitText = ControlLimitText = SigmaText =             NormalityText = string.Empty;
            IndividualHint = XbarHint = EwmaHint = CusumHint = string.Empty;
            HasIndividualHint = false;
            HasXbarHint = false;
            HasChartSampleHint = false;
            return;
        }

        var item = option.Item;
        HasItem = true;

        string label = ItemLabel(item.ItemKey);
        string unit = item.Unit ?? string.Empty;
        string model = string.IsNullOrWhiteSpace(SelectedGroup?.ModelName) ? "—" : SelectedGroup!.ModelName;
        ChartHeadingText = Loc.F("QaSpcChartHeading", "{0} · {1} · {2}", model, label, SelectedGroup?.VersionLabel ?? string.Empty);

        // 样本量提示（过程能力口径）
        HasSampleWarning = !item.Capability.HasEnoughSamples;
        SampleWarningText = item.Capability.HasEnoughSamples
            ? string.Empty
            : Loc.F(
                "QaSpcSampleWarn",
                "Sample size is low: {0} pcs; {1} needs at least {2}, capability recommends ≥{3} pcs.",
                item.SampleCount,
                label,
                item.Individual.MinSamples,
                item.Capability.RecommendedSamples);

        // 能力与规格限（口径一：规格限）
        var cap = item.Capability;
        string capabilityBase = cap.HasAnyIndex
            ? Loc.F(
                "QaSpcCapability",
                "Cp {0} · Cpk {1} · Pp {2} · Ppk {3}",
                FormatIndex(cap.Cp),
                FormatIndex(cap.Cpk),
                FormatIndex(cap.Pp),
                FormatIndex(cap.Ppk))
            : Loc.T("QaSpcCapabilityNone", "No spec limits: Cp/Cpk/Pp/Ppk cannot be computed.");
        if (cap.CpkLower.HasValue && cap.CpkUpper.HasValue)
        {
            capabilityBase += " · " + Loc.F(
                "QaSpcCapabilityCi",
                "Cpk 95% CI {0}",
                $"{FormatIndex(cap.CpkLower)} ~ {FormatIndex(cap.CpkUpper)}");
        }
        if (cap.NonNormalPpk.HasValue)
        {
            capabilityBase += " · " + Loc.F(
                "QaSpcNonNormalPercentile",
                "non-normal percentile Ppk {0}",
                FormatIndex(cap.NonNormalPpk));
        }
        CapabilityText = capabilityBase;

        SpecLimitText = item.Lsl.HasValue && item.Usl.HasValue
            ? Loc.F(
                "QaSpcSpecLimit",
                "LSL {0:0.###} / USL {1:0.###} {2} — from the frozen recipe snapshot; used for judgment and Cp/Cpk only.",
                item.Lsl.Value,
                item.Usl.Value,
                unit)
            : item.Lsl.HasValue
                ? Loc.F(
                    "QaSpcSpecLimitLower",
                    "LSL {0:0.###} {1} — one-sided spec (lower bound only), from the frozen recipe snapshot.",
                    item.Lsl.Value,
                    unit)
                : item.Usl.HasValue
                    ? Loc.F(
                        "QaSpcSpecLimitUpper",
                        "USL {0:0.###} {1} — one-sided spec (upper bound only), from the frozen recipe snapshot.",
                        item.Usl.Value,
                        unit)
                    : Loc.T("QaSpcSpecLimitMissing", "No spec limits (legacy record without snapshot); capability is not available.");

        // 控制限（口径二：过程自身波动）
        var individual = item.Individual;
        ControlLimitText = Loc.F(
            "QaSpcControlLimit",
            "LCL {0:0.###} / CL {1:0.###} / UCL {2:0.###} {3} — from process variation (±3σ), unrelated to spec limits.",
            individual.LowerControlLimit,
            individual.CenterLine,
            individual.UpperControlLimit,
            unit);
        SigmaText = Loc.F(
            "QaSpcSigma",
            "Within σ {0:0.####} · overall σ {1:0.####} · n={2}",
            cap.SigmaWithin,
            cap.SigmaOverall,
            cap.Count);

        // 正态性
        var normality = item.Normality;
        NormalityAttention = normality.Verdict is SpcNormalityVerdict.Suspect or SpcNormalityVerdict.NonNormal;
        NormalityText = normality.Verdict switch
        {
            SpcNormalityVerdict.Normal => Loc.F(
                "QaSpcNormalityNormal",
                "Normal (AD={0:0.###}, p={1:0.000}; skewness {2:0.##}, excess kurtosis {3:0.##}).",
                normality.AdStatistic,
                normality.PValue,
                normality.Skewness,
                normality.ExcessKurtosis),
            SpcNormalityVerdict.Suspect => Loc.F(
                "QaSpcNormalitySuspect",
                "Normality suspect (AD={0:0.###}, p={1:0.000}); treat Cp/Cpk with caution.",
                normality.AdStatistic,
                normality.PValue),
            SpcNormalityVerdict.NonNormal => Loc.F(
                "QaSpcNormalityNonNormal",
                "Significantly non-normal (AD={0:0.###}, p={1:0.000}); Cp/Cpk are for reference only — consider percentile / non-parametric assessment.",
                normality.AdStatistic,
                normality.PValue),
            _ => Loc.F(
                "QaSpcNormalityInsufficient",
                "Not evaluated: {0} pcs, at least {1} pcs are required.",
                normality.SampleCount,
                normality.MinSamples)
        };

        // 控制图
        SelectedLsl = item.Lsl;
        SelectedUsl = item.Usl;
        ISeries = item.Individual;
        MrSeries = item.MovingRange;
        XbarSeries = item.Xbar;
        RangeSeries = item.Range;
        EwmaSeries = item.Ewma;
        CusumSeries = item.Cusum;
        HasXbarCharts = item.Xbar is { HasPoints: true } && item.Range is { HasPoints: true };

        IndividualHint = item.Individual.HasEnoughSamples
            ? string.Empty
            : Loc.F(
                "QaSpcHintImr",
                "I-MR sample is low: {0} pcs, at least {1} pcs are recommended; control limits are provisional.",
                item.Individual.SampleCount,
                item.Individual.MinSamples);
        XbarHint = item.Xbar == null || item.Xbar.HasEnoughSamples
            ? string.Empty
            : Loc.F(
                "QaSpcHintXbar",
                "X̄-R sample is low: {0} subgroup(s) of {1}; at least {2} subgroups ({3} pcs) are recommended.",
                item.Xbar?.Points.Count ?? 0,
                item.Xbar?.SubgroupSize ?? SpcThresholds.DefaultSubgroupSize,
                SpcThresholds.MinSubgroups,
                (item.Xbar?.SubgroupSize ?? SpcThresholds.DefaultSubgroupSize) * SpcThresholds.MinSubgroups);
        EwmaHint = item.Ewma.HasEnoughSamples
            ? string.Empty
            : Loc.F(
                "QaSpcHintChart",
                "EWMA/CUSUM sample is low: {0} pcs, at least {1} pcs are recommended; results are provisional.",
                item.SampleCount,
                SpcThresholds.MinChartSamples);
        CusumHint = EwmaHint;
        HasIndividualHint = !string.IsNullOrEmpty(IndividualHint);
        HasXbarHint = !string.IsNullOrEmpty(XbarHint);
        HasChartSampleHint = !string.IsNullOrEmpty(EwmaHint);

        // 异常点（全部可下钻）
        Violations.Clear();
        foreach (var violation in item.Violations)
        {
            Violations.Add(new SpcViolationItem
            {
                Source = violation,
                ChartText = ChartKeyText(violation.Chart),
                RuleText = RuleText(violation),
                TimeText = violation.Time.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ValueText = violation.Value.ToString("0.###", CultureInfo.InvariantCulture) + " " + unit,
                LimitText = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} {1:0.###} {2}",
                    violation.LimitSide,
                    violation.Limit,
                    unit),
                RecordId = violation.RecId,
                Detail = violation.Detail,
                IsCritical = violation.RuleKey is SpcRuleKeys.BeyondLimits or SpcRuleKeys.Ewma or SpcRuleKeys.Cusum
            });
        }
        HasViolations = Violations.Count > 0;
        // 表内可见约 7 行（MaxHeight 320 - 表头 40 / 行高 38）：超出时明确提示可在表内滚动查看
        HasViolationOverflow = Violations.Count > 7;
        ViolationCountText = HasViolations
            ? Loc.F("QaSpcViolationCount", "{0} anomaly point(s)", Violations.Count)
            : string.Empty;
    }

    private static string FormatIndex(double? value)
        => value.HasValue ? value.Value.ToString("0.00", CultureInfo.InvariantCulture) : "—";

    private static string ChartKeyText(SpcChartKind kind) => kind switch
    {
        SpcChartKind.Individual => "I",
        SpcChartKind.MovingRange => "MR",
        SpcChartKind.Xbar => "X̄",
        SpcChartKind.Range => "R",
        SpcChartKind.Ewma => "EWMA",
        SpcChartKind.Cusum => "CUSUM",
        _ => kind.ToString()
    };

    private static string RuleText(SpcViolation violation) => violation.RuleKey switch
    {
        SpcRuleKeys.BeyondLimits => Loc.T("QaSpcRuleBeyond", "Beyond control limit"),
        SpcRuleKeys.RunShift => Loc.F("QaSpcRuleRun", "{0}+ consecutive points on one side", SpcThresholds.RunLength),
        SpcRuleKeys.MovingRange => Loc.T("QaSpcRuleMr", "Moving range above UCL"),
        SpcRuleKeys.RangeOut => Loc.T("QaSpcRuleRange", "Subgroup range out of limits"),
        SpcRuleKeys.Ewma => Loc.T("QaSpcRuleEwma", "EWMA beyond limit"),
        SpcRuleKeys.Cusum => Loc.T("QaSpcRuleCusum", "CUSUM alarm"),
        _ => Loc.T("QaRuleOther", "Other rule")
    };

    private static string ItemLabel(string key) => QualityLabels.Item(key);

    // ── 下钻 ────────────────────────────────────────────────────────────────

    [RelayCommand]
    private Task DrillDownViolationAsync(SpcViolationItem? item)
    {
        if (item == null) return Task.CompletedTask;
        var violation = item.Source;
        var day = violation.Time.Date;
        int? lineNum = _query?.LineNum;
        var request = new QualityDrilldownRequest(
            Source: QualityDrilldownSource.Spc,
            FromInclusive: day,
            ToExclusive: day.AddDays(1),
            ModelName: SelectedGroup?.ModelName,
            LineNum: lineNum,
            ItemKey: SelectedItem?.ItemKey,
            SpecVersionKey: SelectedGroup?.SpecVersionKey,
            Standard: SelectedGroup?.Standard,
            RecId: violation.RecId);
        return RequestDrilldownAsync(request);
    }

    [RelayCommand]
    private Task DrillDownWarningAsync(SpcWarningItem? item)
    {
        if (item == null) return Task.CompletedTask;
        var warning = item.Source;
        var request = new QualityDrilldownRequest(
            Source: QualityDrilldownSource.Spc,
            FromInclusive: warning.WindowStart,
            ToExclusive: warning.WindowEndExclusive,
            ModelName: warning.ModelName,
            LineNum: _query?.LineNum,
            ItemKey: warning.ItemKey,
            SpecVersionKey: warning.SpecVersionKey,
            Standard: warning.Standard);
        return RequestDrilldownAsync(request);
    }

    [RelayCommand]
    private void OpenWarning(SpcWarningItem? item)
    {
        if (item == null) return;
        var warning = item.Source;
        var group = Groups.FirstOrDefault(x =>
            string.Equals(x.ModelName, warning.ModelName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Standard, warning.Standard, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.SpecVersionKey, warning.SpecVersionKey, StringComparison.Ordinal));
        if (group == null) return;

        if (!ReferenceEquals(SelectedGroup, group))
        {
            SelectedGroup = group; // triggers RebuildItems
        }
        var target = Items.FirstOrDefault(x =>
            string.Equals(x.ItemKey, warning.ItemKey, StringComparison.Ordinal));
        if (target != null && !ReferenceEquals(SelectedItem, target))
            SelectedItem = target;
    }

    private Task RequestDrilldownAsync(QualityDrilldownRequest request)
    {
        if (request.ToExclusive <= request.FromInclusive) return Task.CompletedTask;
        return DrilldownRequested?.Invoke(request) ?? Task.CompletedTask;
    }
}
