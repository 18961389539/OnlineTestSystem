using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>曲线统计分组下拉项。</summary>
public sealed class CurveGroupOption
{
    public string GroupKey { get; init; } = string.Empty;
    public string Display { get; init; } = string.Empty;
    public CurveGroupSummary Group { get; init; } = null!;
}

/// <summary>各孔位曲线点统计的一行。</summary>
public sealed class CurveHoleItem
{
    public string HoleText { get; init; } = string.Empty;
    public string StepText { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string FlowText { get; init; } = string.Empty;
    public string P2Text { get; init; } = string.Empty;
    public string EtaText { get; init; } = string.Empty;
    public string VacuumText { get; init; } = string.Empty;
}

/// <summary>孔位分项过程能力的一行。</summary>
public sealed class CurveCapabilityItem
{
    public string HoleText { get; init; } = string.Empty;
    public string StepText { get; init; } = string.Empty;
    public string MetricLabel { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string MeanText { get; init; } = string.Empty;
    public string LimitsText { get; init; } = string.Empty;
    public string CpText { get; init; } = string.Empty;
    public string CpkText { get; init; } = string.Empty;
    public string PpText { get; init; } = string.Empty;
    public string PpkText { get; init; } = string.Empty;
    public bool IsNonNormal { get; init; }
    public string Tooltip { get; init; } = string.Empty;
}

/// <summary>曲线级特征统计的一行。</summary>
public sealed class CurveFeatureItem
{
    public string FeatureLabel { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string MeanText { get; init; } = string.Empty;
    public string StdText { get; init; } = string.Empty;
    public string RangeText { get; init; } = string.Empty;
    public string PercentileText { get; init; } = string.Empty;
}

/// <summary>异常曲线清单的一行。</summary>
public sealed class CurveAnomalyItem
{
    public string TimeText { get; init; } = string.Empty;
    public string Sn { get; init; } = string.Empty;
    public string RecId { get; init; } = string.Empty;
    public string KindText { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public string TechnicalMessage { get; init; } = string.Empty;
}

/// <summary>
/// 「空气性能曲线」页签视图模型：懒加载（条件变化 Invalidate，进入页签 EnsureLoadedAsync），
/// 口径与 QualityCurveService 一致；界面文案可随语言切换在不重新查库的情况下重建。
/// </summary>
public sealed partial class QualityCurveViewModel : ObservableObject
{
    private readonly QualityCurveService _service;
    private QualityQuery? _query;
    private QualityCurveReport? _report;
    private bool _loaded;
    private int _loadVersion;
    private CancellationTokenSource? _loadCts;
    private Task _loadTask = Task.CompletedTask;
    private int _loadTaskVersion = -1;
    private bool _suppressGroupSelection;

    public ObservableCollection<CurveGroupOption> GroupOptions { get; } = new();
    public ObservableCollection<CurveHoleItem> Holes { get; } = new();
    public ObservableCollection<CurveCapabilityItem> Capabilities { get; } = new();
    public ObservableCollection<CurveFeatureItem> Features { get; } = new();
    public ObservableCollection<CurveAnomalyItem> Anomalies { get; } = new();

    [ObservableProperty] private CurveGroupOption? _selectedGroup;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private string _errorText = string.Empty;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private string _busyText = string.Empty;
    [ObservableProperty] private string _emptyHint = string.Empty;
    [ObservableProperty] private string _summaryText = string.Empty;
    [ObservableProperty] private string _groupSummaryText = string.Empty;
    [ObservableProperty] private bool _hasHoles;
    [ObservableProperty] private bool _hasCapabilities;
    [ObservableProperty] private bool _hasFeatures;
    [ObservableProperty] private bool _hasAnomalies;

    public QualityCurveViewModel(QualityCurveService service)
    {
        _service = service;
        BusyText = Loc.T("QaCurveBusy", "Computing air performance curve statistics...");
        EmptyHint = Loc.T("QaCurveEmptyNoData", "No test records in the selected range.");
    }

    public void Invalidate(QualityQuery query)
    {
        _query = query;
        _loaded = false;
        _loadVersion++;
        CancelLoad();
    }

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
            HasError = false;
            ErrorText = string.Empty;
            BusyText = Loc.T("QaCurveBusy", "Computing air performance curve statistics...");
            var report = await _service.BuildAsync(query, cts.Token);
            if (version != _loadVersion) return;

            ApplyReport(report);
            _loaded = true;
        }
        catch (OperationCanceledException)
        {
            // 新条件会触发新的加载任务，取消不视为错误。
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;
            Log.Error(ex, "Quality curve analysis failed");
            HasError = true;
            ErrorText = Loc.F("QaCurveError", "Curve analysis failed: {0}", ex.Message);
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
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void ApplyReport(QualityCurveReport report)
    {
        _report = report;
        string? currentKey = SelectedGroup?.GroupKey;

        _suppressGroupSelection = true;
        GroupOptions.Clear();
        foreach (var group in report.Groups)
        {
            GroupOptions.Add(new CurveGroupOption
            {
                GroupKey = group.GroupKey,
                Group = group,
                Display = FormatGroupOption(group)
            });
        }
        _suppressGroupSelection = false;

        BusyText = Loc.T("QaCurveBusy", "Computing air performance curve statistics...");
        SummaryText = Loc.F(
            "QaCurveSummary",
            "Records {0} · formal {1} · with curve {2} · without curve {3} · excluded {4}",
            report.TotalRecords,
            report.FormalRecords,
            report.RecordsWithCurve,
            report.RecordsWithoutCurve,
            report.ExcludedNonFormal);
        EmptyHint = report.TotalRecords == 0
            ? Loc.T("QaCurveEmptyNoData", "No test records in the selected range.")
            : Loc.T(
                "QaCurveEmptyNoCurve",
                "No records in the selected range contain curve points (CurvePointsJson). Check that the recipe enables full-open/efficiency/closed steps and complete more tests.");
        HasData = report.HasData && report.HasCurveData;

        SelectedGroup = GroupOptions.FirstOrDefault(x => x.GroupKey == currentKey) ?? GroupOptions.FirstOrDefault();
        if (SelectedGroup == null) ApplyGroup(null);
    }

    partial void OnSelectedGroupChanged(CurveGroupOption? value)
    {
        if (_suppressGroupSelection) return;
        ApplyGroup(value?.Group);
    }

    private void ApplyGroup(CurveGroupSummary? group)
    {
        Holes.Clear();
        Capabilities.Clear();
        Features.Clear();
        Anomalies.Clear();

        if (group == null)
        {
            GroupSummaryText = string.Empty;
            HasHoles = HasCapabilities = HasFeatures = HasAnomalies = false;
            return;
        }

        GroupSummaryText = Loc.F(
            "QaCurveGroupSummary",
            "Model {0} · standard {1} · version {2} · {3} record(s) ({4} with curve) · {5} anomaly(ies)",
            string.IsNullOrWhiteSpace(group.ModelName) ? "—" : group.ModelName,
            group.Standard,
            group.VersionLabel,
            group.RecordCount,
            group.CurveRecordCount,
            group.AnomalyTotal);

        foreach (var hole in group.Holes)
        {
            Holes.Add(new CurveHoleItem
            {
                HoleText = FormatHole(hole.HoleSizeMm),
                StepText = StepLabel(hole.Step),
                CountText = hole.Count.ToString(CultureInfo.InvariantCulture),
                FlowText = FormatMeanStd(hole.MeanFlow, hole.StdFlow, group.FlowUnit),
                P2Text = FormatMeanStd(hole.MeanInletPower, hole.StdInletPower, "W"),
                EtaText = FormatMeanStd(hole.MeanEfficiency, hole.StdEfficiency, "%"),
                VacuumText = hole.MeanVacuum.HasValue
                    ? FormatMeanStd(hole.MeanVacuum.Value, hole.StdVacuum ?? 0, group.VacuumUnit)
                    : "—"
            });
        }

        foreach (var cap in group.Capabilities)
        {
            double? index = cap.Cpk ?? cap.Ppk;
            string ci = cap.CpkLower.HasValue && cap.CpkUpper.HasValue
                ? $"{FormatIndex(cap.CpkLower)} ~ {FormatIndex(cap.CpkUpper)}"
                : string.Empty;
            Capabilities.Add(new CurveCapabilityItem
            {
                HoleText = FormatHole(cap.HoleSizeMm),
                StepText = StepLabel(cap.Step),
                MetricLabel = MetricLabel(cap.MetricKey),
                CountText = cap.Count.ToString(CultureInfo.InvariantCulture),
                MeanText = $"{cap.Mean.ToString("0.###", CultureInfo.InvariantCulture)} {cap.Unit}".TrimEnd(),
                LimitsText = FormatLimits(cap),
                CpText = FormatIndex(cap.Cp),
                CpkText = FormatIndex(cap.Cpk),
                PpText = FormatIndex(cap.Pp),
                PpkText = FormatIndex(cap.Ppk),
                IsNonNormal = cap.IsNonNormalPercentile,
                Tooltip = cap.IsNonNormalPercentile
                    ? Loc.F("QaCapNonNormalTip",
                        "Anderson-Darling indicates significant non-normality; normal Cpk/Ppk are for reference only. Percentile Ppk = {0}",
                        FormatIndex(cap.NonNormalPpk))
                    : string.IsNullOrEmpty(ci)
                        ? string.Empty
                        : Loc.F("QaCapCpkCiTip", "Cpk 95% confidence interval: {0}", ci)
            });
        }

        foreach (var feature in group.Features)
        {
            Features.Add(new CurveFeatureItem
            {
                FeatureLabel = FeatureLabel(feature.FeatureKey),
                CountText = feature.Count.ToString(CultureInfo.InvariantCulture),
                MeanText = $"{feature.Mean.ToString("0.###", CultureInfo.InvariantCulture)} {feature.Unit}".TrimEnd(),
                StdText = $"{feature.StdDev.ToString("0.###", CultureInfo.InvariantCulture)} {feature.Unit}".TrimEnd(),
                RangeText = $"{feature.Min.ToString("0.###", CultureInfo.InvariantCulture)} ~ {feature.Max.ToString("0.###", CultureInfo.InvariantCulture)} {feature.Unit}".TrimEnd(),
                PercentileText = $"{feature.P5.ToString("0.###", CultureInfo.InvariantCulture)} ~ {feature.P95.ToString("0.###", CultureInfo.InvariantCulture)} {feature.Unit}".TrimEnd()
            });
        }

        foreach (var anomaly in group.Anomalies)
        {
            Anomalies.Add(new CurveAnomalyItem
            {
                TimeText = anomaly.Time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                Sn = anomaly.Sn,
                RecId = anomaly.RecId,
                KindText = AnomalyKindLabel(anomaly.Kind),
                DetailText = AnomalyDetail(anomaly),
                TechnicalMessage = anomaly.Message
            });
        }

        HasHoles = Holes.Count > 0;
        HasCapabilities = Capabilities.Count > 0;
        HasFeatures = Features.Count > 0;
        HasAnomalies = Anomalies.Count > 0;
    }

    /// <summary>语言切换后重建界面文案（不重新查库）。</summary>
    public void RefreshLocalizedText()
    {
        BusyText = Loc.T("QaCurveBusy", "Computing air performance curve statistics...");
        if (_report == null) return;
        ApplyReport(_report);
    }

    // ── 本地化格式化 ───────────────────────────────────────────────────────

    private static string FormatGroupOption(CurveGroupSummary group)
        => Loc.F(
            "QaSpcGroupOption",
            "{0} · {1} · {2} · {3} pcs",
            string.IsNullOrWhiteSpace(group.ModelName) ? "—" : group.ModelName,
            group.Standard,
            group.VersionLabel,
            group.RecordCount);

    private static string FormatHole(double holeSizeMm)
        => holeSizeMm <= 0.001
            ? Loc.T("QaCurveHoleClosed", "Closed (Ø0)")
            : string.Format(CultureInfo.InvariantCulture, "Ø{0:0.###} mm", holeSizeMm);

    private static string StepLabel(string? step) => step?.ToUpperInvariant() switch
    {
        "OPEN" => Loc.T("QaCurveStepOpen", "Full open"),
        "ETA1" => Loc.T("QaCurveStepEta1", "Efficiency 1"),
        "ETA2" => Loc.T("QaCurveStepEta2", "Efficiency 2"),
        "ETA3" => Loc.T("QaCurveStepEta3", "Efficiency 3"),
        "VAC" => Loc.T("QaCurveStepVac", "Closed"),
        _ => string.IsNullOrWhiteSpace(step) ? "—" : step!
    };

    private static string MetricLabel(string key) => key switch
    {
        QualityCurveKeys.MetricFlow => Loc.T("QaCurveMetricFlow", "Air flow"),
        QualityCurveKeys.MetricInletPower => Loc.T("QaCurveMetricP2", "Suction power"),
        QualityCurveKeys.MetricEfficiency => Loc.T("QaCurveMetricEta", "Efficiency"),
        QualityCurveKeys.MetricVacuum => Loc.T("QaCurveMetricVacuum", "Vacuum"),
        _ => key
    };

    private static string FeatureLabel(string key) => key switch
    {
        QualityCurveKeys.FeatureMaxAirPower => Loc.T("QaCurveFeatureMaxP2", "Max suction power (curve)"),
        QualityCurveKeys.FeatureMaxFlow => Loc.T("QaCurveFeatureMaxFlow", "Max air flow (curve)"),
        QualityCurveKeys.FeaturePeakFlow => Loc.T("QaCurveFeaturePeakFlow", "Flow at peak power"),
        QualityCurveKeys.FeaturePeakInletPower => Loc.T("QaCurveFeaturePeakPower", "Suction power at peak"),
        QualityCurveKeys.FeatureClosedVacuum => Loc.T("QaCurveFeatureClosedVacuum", "Closed vacuum"),
        QualityCurveKeys.FeatureFullness => Loc.T("QaCurveFeatureFullness", "Curve fullness"),
        QualityCurveKeys.FeatureDeviation => Loc.T("QaCurveFeatureDeviation", "Curve deviation"),
        _ => key
    };

    private static string AnomalyKindLabel(string kind) => kind switch
    {
        QualityCurveKeys.AnomalyNoCurve => Loc.T("QaCurveAnomalyKindNoCurve", "No curve"),
        QualityCurveKeys.AnomalyInsufficientPoints => Loc.T("QaCurveAnomalyKindInsufficient", "Too few points"),
        QualityCurveKeys.AnomalyMissingHole => Loc.T("QaCurveAnomalyKindMissingHole", "Missing hole"),
        QualityCurveKeys.AnomalyFlowOrder => Loc.T("QaCurveAnomalyKindFlowOrder", "Flow order"),
        QualityCurveKeys.AnomalyShapeFit => Loc.T("QaCurveAnomalyKindShapeFit", "Curve shape"),
        QualityCurveKeys.AnomalyDeviationOutlier => Loc.T("QaCurveAnomalyKindDeviation", "Mean deviation"),
        _ => kind
    };

    private static string AnomalyDetail(CurveAnomalyRow anomaly) => anomaly.Kind switch
    {
        QualityCurveKeys.AnomalyNoCurve =>
            Loc.T("QaCurveAnomalyNoCurve", "No curve points recorded"),
        QualityCurveKeys.AnomalyInsufficientPoints =>
            Loc.F("QaCurveAnomalyInsufficient", "Only {0:0} point(s); at least {1:0} required",
                anomaly.Value ?? 0, anomaly.Threshold ?? QualityCurveKeys.MinPointsForCurve),
        QualityCurveKeys.AnomalyMissingHole =>
            Loc.F("QaCurveAnomalyMissingHole", "Curve point for hole {0:0.###} mm is missing",
                anomaly.HoleSizeMm ?? 0),
        QualityCurveKeys.AnomalyFlowOrder =>
            Loc.F("QaCurveAnomalyFlowOrder",
                "Flow at smaller hole {0:0.###} mm ({1:0.##}) exceeds the larger-hole limit {2:0.##}",
                anomaly.HoleSizeMm ?? 0, anomaly.Value ?? 0, anomaly.Threshold ?? 0),
        QualityCurveKeys.AnomalyShapeFit =>
            Loc.F("QaCurveAnomalyShapeFit", "P2–Q quadratic fit R² {0:0.00} is below {1:0.00}",
                anomaly.Value ?? 0, anomaly.Threshold ?? QualityCurveKeys.ShapeFitMinR2),
        QualityCurveKeys.AnomalyDeviationOutlier =>
            Loc.F("QaCurveAnomalyDeviation",
                "Suction power at hole {0:0.###} mm deviates {1:0.0}% from the group mean curve (threshold {2:0.0}%)",
                anomaly.HoleSizeMm ?? 0, anomaly.Value ?? 0, anomaly.Threshold ?? QualityCurveKeys.DeviationOutlierPercent),
        _ => anomaly.Message
    };

    private static string FormatMeanStd(double mean, double std, string unit)
        => $"{mean.ToString("0.##", CultureInfo.InvariantCulture)} ± {std.ToString("0.##", CultureInfo.InvariantCulture)} {unit}".TrimEnd();

    private static string FormatIndex(double? value)
        => value.HasValue ? value.Value.ToString("0.000", CultureInfo.InvariantCulture) : "—";

    private static string FormatLimits(CurveHoleCapabilityRow row)
    {
        if (row.HasLimits)
            return $"{row.Lsl:0.###} ~ {row.Usl:0.###} {row.Unit}".TrimEnd();
        if (row.Usl.HasValue)
            return $"≤ {row.Usl:0.###} {row.Unit}".TrimEnd();
        if (row.Lsl.HasValue)
            return $"≥ {row.Lsl:0.###} {row.Unit}".TrimEnd();
        return "—";
    }
}
