using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的分层加载部分：概览 → 趋势 → NG/节拍/数据健康 → 过程能力（按页签）→ 周期对比（主动查询）。
/// 每层结果落地前都校验查询版本，旧查询的晚到结果不会覆盖新条件的结果。
/// </summary>
public sealed partial class QualityStatsViewModel
{
    private CancellationTokenSource? _refreshCts;
    private int _refreshVersion;
    private int _appliedOverviewVersion;
    private QualityQuery? _currentQuery;
    private bool _capabilityLoaded;
    private Task _capabilityTask = Task.CompletedTask;
    private int _capabilityTaskVersion = -1;
    private bool _comparisonLoaded;
    private Task _comparisonTask = Task.CompletedTask;
    private int _comparisonTaskVersion = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowComparisonPlaceholder))]
    private bool _isComparisonLoading;

    partial void OnIsComparisonLoadingChanged(bool value) => RefreshComparisonButtonText();

    private bool IsCurrentRefresh(int version) => version == _refreshVersion;

    private void CancelRefresh()
    {
        var cts = _refreshCts;
        _refreshCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    /// <summary>把第一层概览铺到界面：立即展示总数/OK/NG/良率，其余分层区域先清空等待各自加载。</summary>
    public void ApplyOverview(QualityOverview overview)
    {
        _summary = new QualitySummary(
            From: overview.From,
            To: overview.To,
            ModelName: overview.ModelName,
            LineNum: overview.LineNum,
            GroupBy: overview.GroupBy,
            Total: overview.Total,
            Ok: overview.Ok,
            Ng: overview.Ng,
            NgOccurrences: 0,
            NgWithoutReason: 0,
            TrendDeltaPoints: 0,
            ShiftStartHour: overview.ShiftStartHour,
            ShiftLengthHours: overview.ShiftLengthHours,
            Buckets: Array.Empty<QualityBucket>(),
            NgReasons: Array.Empty<NgReasonItem>(),
            Capability: Array.Empty<CapabilityRow>(),
            Takt: new TaktStats(0, 0, 0, 0, 0, 0, 0))
        {
            Standard = overview.Standard
        };

        HasData = overview.HasData;
        EmptyHint = overview.HasData ? string.Empty : Loc.T("QaNoData", "No test records in the selected range.");
        RefreshEmptyActionText(overview.ModelName);
        RangeText = Loc.F("QaRange", "{0} ~ {1} · shift starts {2:00}:00, {3}h per shift",
            overview.From.ToString("d"), overview.To.ToString("d"),
            overview.ShiftStartHour, overview.ShiftLengthHours);
        TotalText = overview.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        OkText = overview.Ok.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NgText = overview.Ng.ToString(System.Globalization.CultureInfo.InvariantCulture);
        YieldText = overview.YieldPercent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        UpdateYieldBelowTarget();
        TrendText = string.Empty;
        NgDetailText = overview.Ng == 0 ? Loc.T("QaNoNg", "No NG in this range") : string.Empty;
        NgSummaryText = overview.Ng == 0 ? Loc.T("QaNoNgShort", "No NG") : string.Empty;

        Buckets.Clear();
        BucketCountText = Loc.F("QaBucketCount2", "{0} group(s)", 0);
        HasSingleBucket = false;
        SingleBucket = null;
        SingleBucketYieldText = string.Empty;
        SingleBucketYieldBelowTarget = false;
        SingleBucketMetaText = string.Empty;
        SingleBucketNgText = string.Empty;

        NgReasons.Clear();
        NgReasonCountText = Loc.F("QaNgReasonCount", "{0} cause(s)", 0);
        ApplyTakt(new TaktStats(0, 0, 0, 0, 0, 0, 0));

        Capability.Clear();
        CapabilityCountText = Loc.F("QaCapabilityCount", "{0} item(s)", 0);
        HasCapability = false;
        ApplyDataHealth(QualityDataHealth.Empty);

        Comparisons.Clear();
        ComparisonNote = string.Empty;
        HasComparisons = false;
        _comparisonLoaded = false;

        RefreshConclusion();
    }

    public void ApplyTrend(QualityTrendData trend)
    {
        if (_summary == null) return;
        _summary = _summary with
        {
            Buckets = trend.Buckets,
            TrendDeltaPoints = trend.TrendDeltaPoints
        };
        TrendText = Math.Abs(trend.TrendDeltaPoints) < 0.05
            ? Loc.T("QaTrendFlat", "Yield is flat versus the first half of the range")
            : Loc.F("QaTrend", "Second half {0} by {1:0.0} pts vs. first half",
                trend.TrendDeltaPoints > 0
                    ? Loc.T("QaTrendUp", "improved")
                    : Loc.T("QaTrendDown", "dropped"),
                Math.Abs(trend.TrendDeltaPoints));
        ApplyBuckets(_summary);
        RefreshConclusion();
    }

    public void ApplyNgAnalysis(QualityNgAnalysis analysis)
    {
        if (_summary == null) return;
        _summary = _summary with
        {
            NgReasons = analysis.NgReasons,
            NgOccurrences = analysis.NgOccurrences,
            NgWithoutReason = analysis.NgWithoutReason,
            Takt = analysis.Takt
        };
        NgDetailText = _summary.Ng == 0
            ? Loc.T("QaNoNg", "No NG in this range")
            : Loc.F("QaNgDetail", "{0} NG unit(s) · {1} out-of-limit item(s) · {2} without identifiable cause",
                _summary.Ng, analysis.NgOccurrences, analysis.NgWithoutReason);
        NgSummaryText = _summary.Ng == 0
            ? Loc.T("QaNoNgShort", "No NG")
            : Loc.F("QaNgSummary", "{0} out-of-limit item(s) · {1} unidentified",
                analysis.NgOccurrences, analysis.NgWithoutReason);
        ApplyTakt(analysis.Takt);
        ApplyNgReasons(_summary);
        RefreshConclusion();
    }

    public void ApplyDataHealthLayer(QualityDataHealth health)
    {
        if (_summary == null) return;
        _summary = _summary with { DataHealth = health };
        ApplyDataHealth(health);
    }

    public void ApplyCapabilityLayer(IReadOnlyList<CapabilityRow> rows)
    {
        if (_summary == null) return;
        _summary = _summary with { Capability = rows };
        ApplyCapability(_summary);
        RefreshConclusion();
    }

    public void ApplyComparisonLayer(QualityComparisonSummary comparisons)
    {
        if (_summary == null) return;
        _summary = _summary with { Comparisons = comparisons };
        ApplyComparisons(comparisons);
        RefreshConclusion();
    }

    /// <summary>
    /// 第四层：过程能力（Cp/Cpk/Pp/Ppk）。概览刷新后在后台预取，进入页签、导出与结论卡
    /// 共用同一任务；重复调用返回进行中的任务，不重复查库。查询失效后旧任务按版本号丢弃。
    /// </summary>
    private Task EnsureCapabilityAsync()
    {
        if (_currentQuery == null || _capabilityLoaded) return Task.CompletedTask;
        int version = _refreshVersion;
        if (_capabilityTaskVersion == version && !_capabilityTask.IsCompleted)
            return _capabilityTask;
        if (_appliedOverviewVersion != version) return Task.CompletedTask;

        var query = _currentQuery;
        var token = _refreshCts?.Token ?? CancellationToken.None;
        _capabilityTaskVersion = version;
        _capabilityTask = LoadCapabilityCoreAsync(version, query, token);
        return _capabilityTask;
    }

    private async Task LoadCapabilityCoreAsync(int version, QualityQuery query, CancellationToken token)
    {
        try
        {
            var rows = await _service.GetCapabilityAsync(query, ct: token);
            if (!IsCurrentRefresh(version)) return;
            _capabilityLoaded = true;
            ApplyCapabilityLayer(rows);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentRefresh(version))
                Log.Warning(ex, "Quality capability load failed");
        }
    }

    /// <summary>第五层：周期对比由用户主动点击查询，不随页面首屏自动计算；导出前会自动补齐。</summary>
    [RelayCommand]
    public Task LoadComparisonAsync() => EnsureComparisonLoadedAsync();

    private Task EnsureComparisonLoadedAsync()
    {
        if (_currentQuery == null || _comparisonLoaded) return Task.CompletedTask;
        int version = _refreshVersion;
        if (_comparisonTaskVersion == version && !_comparisonTask.IsCompleted)
            return _comparisonTask;
        if (_appliedOverviewVersion != version) return Task.CompletedTask;

        var query = _currentQuery;
        var token = _refreshCts?.Token ?? CancellationToken.None;
        _comparisonTaskVersion = version;
        _comparisonTask = LoadComparisonCoreAsync(version, query, token);
        return _comparisonTask;
    }

    private async Task LoadComparisonCoreAsync(int version, QualityQuery query, CancellationToken token)
    {
        IsComparisonLoading = true;
        try
        {
            var comparisons = await _service.GetComparisonAsync(query, ct: token);
            if (!IsCurrentRefresh(version)) return;
            _comparisonLoaded = true;
            ApplyComparisonLayer(comparisons);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentRefresh(version))
            {
                Log.Warning(ex, "Quality comparison load failed");
                ErrorText = Loc.F("QaErrRefresh", "Statistics failed: {0}", ex.Message);
            }
        }
        finally
        {
            if (IsCurrentRefresh(version))
                IsComparisonLoading = false;
        }
    }
}
