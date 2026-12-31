using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>复测明细的一行。</summary>
public sealed class InsightRetestItem
{
    public string Sn { get; init; } = string.Empty;
    public string TestCountText { get; init; } = string.Empty;
    public string FirstResult { get; init; } = string.Empty;
    public string FinalResult { get; init; } = string.Empty;
    public string FirstTimeText { get; init; } = string.Empty;
    public string LastTimeText { get; init; } = string.Empty;
}

/// <summary>环境相关性表的一行。</summary>
public sealed class InsightEnvironmentItem
{
    public string ModelName { get; init; } = string.Empty;
    public string ItemLabel { get; init; } = string.Empty;
    public string SampleCountText { get; init; } = string.Empty;
    public string TemperatureText { get; init; } = string.Empty;
    public string HumidityText { get; init; } = string.Empty;
    public string PressureText { get; init; } = string.Empty;
    public bool TemperatureStrong { get; init; }
    public bool HumidityStrong { get; init; }
    public bool PressureStrong { get; init; }
}

/// <summary>标定档对比表的一行。</summary>
public sealed class InsightCalibrationItem
{
    public string ModelName { get; init; } = string.Empty;
    public string ProfileText { get; init; } = string.Empty;
    public bool FromSnapshot { get; init; }
    public string CountText { get; init; } = string.Empty;
    public string YieldText { get; init; } = string.Empty;
    public string QText { get; init; } = string.Empty;
    public string P2Text { get; init; } = string.Empty;
    public string EtaText { get; init; } = string.Empty;
    public string VacuumText { get; init; } = string.Empty;
}

/// <summary>性能余量表的一行。</summary>
public sealed class InsightMarginItem
{
    public string ModelName { get; init; } = string.Empty;
    public string ItemLabel { get; init; } = string.Empty;
    public string CountText { get; init; } = string.Empty;
    public string MeanMarginText { get; init; } = string.Empty;
    public string P5MarginText { get; init; } = string.Empty;
    public string CriticalText { get; init; } = string.Empty;
    public string CriticalRateText { get; init; } = string.Empty;
    public string LimitSourceText { get; init; } = string.Empty;
    public bool IsCritical { get; init; }
    public bool IsLowMargin { get; init; }
    public bool UsesCurrentLimits { get; init; }
}

/// <summary>
/// “深入分析”标签的独立视图模型：按父页面的查询条件懒加载，
/// 不阻塞良率/Pareto 的刷新；语言切换时只重建文案，不再查库。
/// </summary>
public partial class QualityInsightsViewModel : ObservableObject
{
    private readonly QualityInsightService _service;
    private QualityQuery? _query;
    private QualityInsightSummary? _summary;
    private bool _loaded;
    private int _loadVersion;
    private int _environmentExcludedRecords;

    public ObservableCollection<InsightRetestItem> Retests { get; } = new();
    public ObservableCollection<InsightEnvironmentItem> Environment { get; } = new();
    public ObservableCollection<InsightCalibrationItem> Calibrations { get; } = new();
    public ObservableCollection<InsightMarginItem> Margins { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool _hasData;

    [ObservableProperty] private string _emptyHint = string.Empty;
    [ObservableProperty] private string _busyText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool ShowEmpty => !HasData && !IsBusy;

    [ObservableProperty] private string _fpyText = "—";
    [ObservableProperty] private string _fpySubText = string.Empty;
    [ObservableProperty] private string _retestText = "—";
    [ObservableProperty] private string _retestSubText = string.Empty;
    [ObservableProperty] private string _finalYieldText = "—";
    [ObservableProperty] private string _finalYieldSubText = string.Empty;
    [ObservableProperty] private string _recoveryText = "—";
    [ObservableProperty] private string _recoverySubText = string.Empty;

    [ObservableProperty] private bool _hasTraceabilityHint;
    [ObservableProperty] private string _traceabilityHint = string.Empty;
    [ObservableProperty] private bool _hasSnapshotHint;
    [ObservableProperty] private string _snapshotHint = string.Empty;
    [ObservableProperty] private bool _hasVolumeHint;
    [ObservableProperty] private string _volumeHint = string.Empty;

    [ObservableProperty] private bool _hasRetests;
    [ObservableProperty] private bool _hasEnvironment;
    [ObservableProperty] private bool _hasCalibrations;
    [ObservableProperty] private bool _hasMargins;
    [ObservableProperty] private string _environmentNote = string.Empty;

    public QualityInsightsViewModel(QualityInsightService service)
    {
        _service = service;
        BusyText = Loc.T("QiBusy", "Analyzing...");
        EnvironmentNote = BuildEnvironmentNote();
    }

    /// <summary>筛选条件变化后调用：标记数据过期，下次进入标签时重新查询。</summary>
    public void Invalidate(QualityQuery query)
    {
        _query = query;
        _loaded = false;
        _loadVersion++;
    }

    /// <summary>进入“深入分析”标签时调用；已加载且条件未变时直接复用。</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loaded || _query == null) return;

        // 同一时间只允许一个查询。若期间筛选条件变化，旧结果会被版本号丢弃，
        // 并在 finally 中自动按最新条件重载，避免页面停留在旧数据。
        if (IsBusy) return;

        var query = _query;
        int version = _loadVersion;
        bool retryWithLatestQuery = false;

        try
        {
            IsBusy = true;
            ErrorText = string.Empty;
            var summary = await _service.BuildAsync(query);
            if (version != _loadVersion)
            {
                retryWithLatestQuery = true;
                return;
            }

            Apply(summary);
            _loaded = true;
        }
        catch (OperationCanceledException)
        {
            // 取消不视为错误；也不自动重试，避免持续取消时形成循环。
        }
        catch (Exception ex)
        {
            if (version != _loadVersion)
            {
                retryWithLatestQuery = true;
                return;
            }

            Log.Error(ex, "Quality insight analysis failed");
            ErrorText = Loc.F("QiError", "Analysis failed: {0}", ex.Message);
            HasData = false;
        }
        finally
        {
            IsBusy = false;

            if (retryWithLatestQuery && _query != null)
                _ = EnsureLoadedAsync();
        }
    }

    /// <summary>
    /// 空态上的「重新计算」：清掉已加载标记后再查一次。
    /// 用途是筛选刚调过、或上一次加载因数据库忙而失败——此时用户只看到"没有数据"，
    /// 没有按钮就只能去改筛选或重进页面。
    /// </summary>
    [RelayCommand]
    private async Task ReloadAsync()
    {
        if (_query is null) return; // 还没拿到筛选条件，等父页面刷新时会自动加载

        _loaded = false;
        _loadVersion++;
        await EnsureLoadedAsync();
    }

    /// <summary>语言切换后重算所有展示文案，不重新查库。</summary>
    public void RefreshLocalizedText()
    {
        BusyText = Loc.T("QiBusy", "Analyzing...");
        EnvironmentNote = BuildEnvironmentNote();
        if (_summary != null) Apply(_summary);
    }

    private void Apply(QualityInsightSummary summary)
    {
        _summary = summary;
        HasData = summary.HasData;
        EmptyHint = Loc.T("QiNoData", "No test records in the selected range.");

        ApplyFirstPass(summary);
        ApplyRetests(summary.Retests);
        _environmentExcludedRecords = summary.EnvironmentExcludedRecords;
        EnvironmentNote = BuildEnvironmentNote();
        ApplyEnvironment(summary.Environment);
        ApplyCalibrations(summary.Calibrations);
        ApplyMargins(summary.Margins);

        HasSnapshotHint = summary.MissingSnapshotRecords > 0;
        SnapshotHint = HasSnapshotHint
            ? Loc.F(
                "QiSnapshotHint",
                "{0} record(s) have a missing or invalid spec snapshot; their limits fall back to the current model.",
                summary.MissingSnapshotRecords)
            : string.Empty;

        HasVolumeHint = summary.TooManyRecords;
        VolumeHint = HasVolumeHint
            ? Loc.T("QiTooMany", "More than 50,000 records are in range; narrow the dates for faster analysis.")
            : string.Empty;
    }

    private void ApplyFirstPass(QualityInsightSummary summary)
    {
        var firstPass = summary.FirstPass;

        HasTraceabilityHint = summary.RecordsAnalyzed > 0 && firstPass.UntraceableRecords > 0;
        TraceabilityHint = HasTraceabilityHint
            ? firstPass.BarcodeTraceable
                ? Loc.F(
                    "QiMixedTraceabilityHint",
                    "{0} record(s) without a traceable SN are excluded from first-pass yield and retest analysis.",
                    firstPass.UntraceableRecords)
                : Loc.F(
                    "QiTraceabilityHint",
                    "Barcode is not enabled; {0} record(s) cannot be grouped by SN, so first-pass yield and retests are unavailable.",
                    firstPass.UntraceableRecords)
            : string.Empty;

        if (!firstPass.BarcodeTraceable || !firstPass.HasData)
        {
            FpyText = "—";
            FpySubText = string.Empty;
            RetestText = "—";
            RetestSubText = string.Empty;
            FinalYieldText = "—";
            FinalYieldSubText = string.Empty;
            RecoveryText = "—";
            RecoverySubText = string.Empty;
            return;
        }

        FpyText = PercentText(firstPass.FpyPercent);
        FpySubText = Loc.F(
            "QiFpySub",
            "{0} of {1} units first-pass OK",
            firstPass.FirstPassOk,
            firstPass.Units);

        RetestText = firstPass.RetestedUnits.ToString(CultureInfo.InvariantCulture);
        RetestSubText = Loc.F(
            "QiRetestSub",
            "{0} of {1} units retested",
            firstPass.RetestedUnits,
            firstPass.Units);

        FinalYieldText = PercentText(firstPass.FinalYieldPercent);
        FinalYieldSubText = Loc.F(
            "QiFinalYieldSub",
            "{0} of {1} units OK after retest",
            firstPass.FinalOk,
            firstPass.Units);

        int firstPassNg = firstPass.Units - firstPass.FirstPassOk;
        if (firstPassNg > 0)
        {
            RecoveryText = PercentText(firstPass.RecoveryPercent);
            RecoverySubText = Loc.F(
                "QiRecoverySub",
                "{0} first-pass NG unit(s) recovered",
                firstPass.Recovered);
        }
        else
        {
            RecoveryText = "—";
            RecoverySubText = Loc.T("QiRecoveryNone", "No first-pass NG units");
        }
    }

    private void ApplyRetests(IReadOnlyList<RetestRow> rows)
    {
        Retests.Clear();
        foreach (var row in rows)
        {
            Retests.Add(new InsightRetestItem
            {
                Sn = row.Sn,
                TestCountText = row.TestCount.ToString(CultureInfo.InvariantCulture),
                FirstResult = row.FirstResult,
                FinalResult = row.FinalResult,
                FirstTimeText = row.FirstTime.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                LastTimeText = row.LastTime.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
            });
        }
        HasRetests = Retests.Count > 0;
    }

    private void ApplyEnvironment(IReadOnlyList<EnvironmentCorrelationRow> rows)
    {
        Environment.Clear();
        foreach (var row in rows)
        {
            Environment.Add(new InsightEnvironmentItem
            {
                ModelName = string.IsNullOrWhiteSpace(row.ModelName) ? "—" : row.ModelName,
                ItemLabel = ItemLabel(row.ItemKey),
                SampleCountText = row.SampleCount.ToString(CultureInfo.InvariantCulture),
                TemperatureText = CorrelationText(row.TemperatureR),
                HumidityText = CorrelationText(row.HumidityR),
                PressureText = CorrelationText(row.PressureR),
                TemperatureStrong = IsStrong(row.TemperatureR),
                HumidityStrong = IsStrong(row.HumidityR),
                PressureStrong = IsStrong(row.PressureR)
            });
        }
        HasEnvironment = Environment.Count > 0;
    }

    private void ApplyCalibrations(IReadOnlyList<CalibrationComparisonRow> rows)
    {
        Calibrations.Clear();
        foreach (var row in rows)
        {
            Calibrations.Add(new InsightCalibrationItem
            {
                ModelName = row.ModelName,
                ProfileText = row.FromSnapshot
                    ? row.ProfileKey
                    : Loc.T("QiUnknown", "Not recorded"),
                FromSnapshot = row.FromSnapshot,
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                YieldText = PercentText(row.YieldPercent),
                QText = MeanText(row.MeanQ, row.QUnit),
                P2Text = MeanText(row.MeanP2, row.P2Unit),
                EtaText = MeanText(row.MeanEta, row.EtaUnit),
                VacuumText = MeanText(row.MeanVacuum, row.VacuumUnit)
            });
        }
        HasCalibrations = Calibrations.Count > 0;
    }

    private void ApplyMargins(IReadOnlyList<MarginRow> rows)
    {
        Margins.Clear();
        foreach (var row in rows)
        {
            Margins.Add(new InsightMarginItem
            {
                ModelName = row.ModelName,
                ItemLabel = ItemLabel(row.ItemKey),
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                MeanMarginText = PercentText(row.MeanMarginPercent),
                P5MarginText = PercentText(row.P5MarginPercent),
                CriticalText = row.CriticalCount.ToString(CultureInfo.InvariantCulture),
                CriticalRateText = PercentText(row.CriticalRatePercent),
                LimitSourceText = LimitSourceText(row),
                IsCritical = row.IsCritical,
                IsLowMargin = row.MeanMarginPercent < QualityInsightKeys.CriticalMarginPercent,
                UsesCurrentLimits = row.HasCurrentLimitFallback
            });
        }
        HasMargins = Margins.Count > 0;
    }

    private string BuildEnvironmentNote()
    {
        string note = Loc.T(
            "QiEnvNote",
            "Correlation is linear only; records using default environment values are excluded.");

        return _environmentExcludedRecords > 0
            ? note + " " + Loc.F(
                "QiEnvExcluded",
                "{0} record(s) with default environment values excluded.",
                _environmentExcludedRecords)
            : note;
    }

    private static string LimitSourceText(MarginRow row)
    {
        if (row.MissingSnapshotCount <= 0)
            return Loc.T("QiLimitSnapshot", "Record snapshot");

        return row.MissingSnapshotCount >= row.Count
            ? Loc.T("QiLimitCurrent", "Current model")
            : Loc.T("QiLimitMixed", "Mixed");
    }

    private static string PercentText(double value)
        => value.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string CorrelationText(double? value)
        => value.HasValue ? value.Value.ToString("0.00", CultureInfo.InvariantCulture) : "—";

    private static bool IsStrong(double? value)
        => value.HasValue && Math.Abs(value.Value) >= QualityInsightKeys.StrongCorrelation;

    private static string MeanText(double? value, string unit)
        => value.HasValue
            ? $"{value.Value.ToString("0.###", CultureInfo.InvariantCulture)} {unit}".TrimEnd()
            : "—";

    private static string ItemLabel(string key) => key switch
    {
        QualityStatisticsKeys.ItemFlow => Loc.T("QaItemFlow", "Air flow"),
        QualityStatisticsKeys.ItemPower => Loc.T("QaItemPower", "Input power"),
        QualityStatisticsKeys.ItemCurrent => Loc.T("QaItemCurrent", "Open current"),
        QualityStatisticsKeys.ItemP2 => Loc.T("QaItemP2", "Suction power"),
        QualityStatisticsKeys.ItemEfficiency => Loc.T("QaItemEfficiency", "Efficiency"),
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Full Closed Vacuum"),
        _ => key
    };
}
