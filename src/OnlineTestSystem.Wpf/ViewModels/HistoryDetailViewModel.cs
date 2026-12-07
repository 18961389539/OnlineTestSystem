using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>详情抽屉里的单个测量项。</summary>
public sealed class DetailMeasurementItem
{
    public string ItemKey { get; init; } = string.Empty;
    public string ItemLabel { get; init; } = string.Empty;
    public string ValueText { get; init; } = string.Empty;
    public string RangeText { get; init; } = string.Empty;
    public string MarginText { get; init; } = string.Empty;
    public string StatusText { get; init; } = string.Empty;
    public bool IsNg { get; init; }
    public bool IsLowMargin { get; init; }
    public bool HasLimits { get; init; }
}

/// <summary>同 SN 复测链中的一条记录。</summary>
public sealed class DetailHistoryItem
{
    public string TimeText { get; init; } = string.Empty;
    public string Result { get; init; } = string.Empty;
    public string QText { get; init; } = string.Empty;
    public string P2Text { get; init; } = string.Empty;
    public string EtaText { get; init; } = string.Empty;
    public string VacuumText { get; init; } = string.Empty;
    public bool IsCurrent { get; init; }
    public bool IsOk { get; init; }
}

/// <summary>
/// 单台测试记录详情：测量项余量、测试条件、规格来源与同 SN 复测链。
/// 只读展示，不修改记录；数据来自现有 testrecord 与规格快照。
/// </summary>
public partial class HistoryDetailViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly TestReportDataBuilder _builder;
    private int _loadVersion;

    public ObservableCollection<DetailMeasurementItem> Measurements { get; } = new();
    public ObservableCollection<DetailHistoryItem> SameSnRecords { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool _hasDetail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private string _errorText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool ShowEmpty => !HasDetail && !IsBusy && !HasError;

    [ObservableProperty] private string _snText = string.Empty;
    [ObservableProperty] private string _recIdText = string.Empty;
    [ObservableProperty] private string _modelText = string.Empty;
    [ObservableProperty] private string _timeText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;
    [ObservableProperty] private bool _isOk;
    [ObservableProperty] private bool _isNg;

    [ObservableProperty] private bool _hasEnvironment;
    [ObservableProperty] private bool _isEnvironmentDefault;
    [ObservableProperty] private string _environmentSourceText = string.Empty;
    [ObservableProperty] private string _temperatureText = "—";
    [ObservableProperty] private string _humidityText = "—";
    [ObservableProperty] private string _pressureText = "—";

    [ObservableProperty] private string _limitSourceText = string.Empty;
    [ObservableProperty] private string _calibrationText = string.Empty;
    [ObservableProperty] private string _stepsText = string.Empty;

    [ObservableProperty] private bool _hasMeasurements;
    [ObservableProperty] private bool _hasSameSnRecords;
    [ObservableProperty] private bool _hasSameSnHint;
    [ObservableProperty] private string _sameSnHint = string.Empty;

    public HistoryDetailViewModel(OnlineTestRepository repo, TestReportDataBuilder? builder = null)
    {
        _repo = repo;
        _builder = builder ?? new TestReportDataBuilder();
    }

    public async Task LoadAsync(TestRecord record, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        int version = ++_loadVersion;

        Measurements.Clear();
        SameSnRecords.Clear();
        HasMeasurements = false;
        HasSameSnRecords = false;
        HasSameSnHint = false;
        SameSnHint = string.Empty;
        HasDetail = false;

        try
        {
            IsBusy = true;
            ErrorText = string.Empty;

            SnText = string.IsNullOrWhiteSpace(record.Sn) ? "—" : record.Sn;
            RecIdText = record.RecId;
            ModelText = record.ModelName;
            TimeText = record.AddTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            ResultText = record.TestValue;
            IsOk = string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase);
            IsNg = string.Equals(record.TestValue, "NG", StringComparison.OrdinalIgnoreCase);

            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            var fallback = await _repo.GetModelByNameAsync(record.ModelName, ct);
            ct.ThrowIfCancellationRequested();
            if (version != _loadVersion) return;
            var items = _builder.BuildMeasuredItems(record, fallback);

            LimitSourceText = snapshot != null
                ? Loc.T("HdLimitSnapshot", "Record snapshot")
                : Loc.T("HdLimitCurrent", "Current model limits");
            CalibrationText = string.IsNullOrWhiteSpace(snapshot?.CalibrationProfile)
                ? Loc.T("HdNotRecorded", "Not recorded")
                : snapshot!.CalibrationProfile;
            StepsText = string.IsNullOrWhiteSpace(snapshot?.Steps)
                ? Loc.T("HdNotRecorded", "Not recorded")
                : snapshot!.Steps;

            foreach (var item in items)
            {
                double? margin = null;
                if (item.HasLimits && item.Hi > item.Lo)
                {
                    margin = Math.Min(item.Value - item.Lo, item.Hi - item.Value)
                             / (item.Hi - item.Lo) * 100.0;
                }

                Measurements.Add(new DetailMeasurementItem
                {
                    ItemKey = item.Key,
                    ItemLabel = ItemLabel(item.Key),
                    ValueText = $"{item.Value.ToString("0.###", CultureInfo.InvariantCulture)} {item.Unit}".TrimEnd(),
                    RangeText = item.HasLimits
                        ? $"{item.Lo.ToString("0.###", CultureInfo.InvariantCulture)} ~ {item.Hi.ToString("0.###", CultureInfo.InvariantCulture)} {item.Unit}".TrimEnd()
                        : "—",
                    MarginText = margin.HasValue
                        ? margin.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%"
                        : "—",
                    StatusText = item.Status switch
                    {
                        JudgementStatus.Ok => "OK",
                        JudgementStatus.Ng => "NG",
                        _ => "—"
                    },
                    IsNg = item.Status == JudgementStatus.Ng,
                    IsLowMargin = margin.HasValue && margin.Value < QualityInsightKeys.CriticalMarginPercent,
                    HasLimits = item.HasLimits
                });
            }
            HasMeasurements = Measurements.Count > 0;

            // 新记录按测试时冻结的来源标志判定；旧记录没有该字段时才退回数值猜测。
            string source = snapshot?.EnvironmentSource ?? string.Empty;
            bool hasSource = !string.IsNullOrWhiteSpace(source);
            bool allZero = record.EnvTempC == 0 && record.EnvHumiRh == 0 && record.EnvPressureKpa == 0;
            bool looksLikeDefaults = Math.Abs(record.EnvTempC - 20.0) < 1e-9
                                     && Math.Abs(record.EnvHumiRh - 60.0) < 1e-9
                                     && Math.Abs(record.EnvPressureKpa - 101.3) < 1e-9;

            IsEnvironmentDefault = hasSource
                ? string.Equals(source, "Default", StringComparison.OrdinalIgnoreCase)
                  || string.Equals(snapshot?.EnvironmentQuality, nameof(EnvironmentDataQuality.Default), StringComparison.OrdinalIgnoreCase)
                  || string.Equals(snapshot?.EnvironmentQuality, nameof(EnvironmentDataQuality.Invalid), StringComparison.OrdinalIgnoreCase)
                : allZero || looksLikeDefaults;
            HasEnvironment = !IsEnvironmentDefault;
            string sourceText = EnvironmentSourceLabel(source);
            if (!string.IsNullOrWhiteSpace(snapshot?.EnvironmentFallbackFields))
                sourceText += Loc.F("HdEnvFallbackFields", "（以下字段使用默认值：{0}）", snapshot.EnvironmentFallbackFields);
            EnvironmentSourceText = hasSource
                ? Loc.F("HdEnvSourceFormat", "环境数据：{0}", sourceText)
                : Loc.T("HdEnvSourceUnknown", "环境数据：未记录（旧记录）");
            TemperatureText = HasEnvironment
                ? record.EnvTempC.ToString("0.0", CultureInfo.InvariantCulture) + " °C"
                : "—";
            HumidityText = HasEnvironment
                ? record.EnvHumiRh.ToString("0.0", CultureInfo.InvariantCulture) + " %RH"
                : "—";
            PressureText = HasEnvironment
                ? record.EnvPressureKpa.ToString("0.0", CultureInfo.InvariantCulture) + " kPa"
                : "—";

            await LoadSameSnAsync(record, fallback, version, ct);
            ct.ThrowIfCancellationRequested();
            if (version != _loadVersion) return;
            HasDetail = true;
        }
        catch (OperationCanceledException)
        {
            // 逐行切换时由更新的请求取消，不视为错误。
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;
            Log.Error(ex, "Load history detail failed for {RecId}", record.RecId);
            ErrorText = Loc.F("HdError", "Failed to load detail: {0}", ex.Message);
            HasDetail = false;
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
        }
    }

    private async Task LoadSameSnAsync(
        TestRecord record,
        VacuumModelSetting? fallbackModel,
        int version,
        CancellationToken ct)
    {
        bool traceable = IsTraceableSn(record);
        if (!traceable)
        {
            HasSameSnHint = true;
            SameSnHint = Loc.T(
                "HdSnUntraceable",
                "Barcode is not enabled for this record; retests cannot be linked by SN.");
            return;
        }

        // 多取一条用于判断是否存在被截断的更旧记录，避免静默截断。
        const int maxShown = 50;
        var list = await _repo.GetRecordsBySnAsync(record.Sn, maxShown + 1, ct);
        ct.ThrowIfCancellationRequested();
        if (version != _loadVersion) return;

        bool truncated = list.Count > maxShown;
        foreach (var item in list.Take(maxShown))
        {
            // 用与报告一致的测量项解析，未启用的步骤显示“—”，而不是把 0 当成实测值。
            var items = _builder.BuildMeasuredItems(item, fallbackModel);
            var flow = items.FirstOrDefault(x => x.Key == QualityStatisticsKeys.ItemFlow);
            var p2 = items.FirstOrDefault(x => x.Key == QualityStatisticsKeys.ItemP2);
            var eta = items.FirstOrDefault(x => x.Key == QualityStatisticsKeys.ItemEfficiency);
            var vacuum = items.FirstOrDefault(x => x.Key == QualityStatisticsKeys.ItemVacuum);

            SameSnRecords.Add(new DetailHistoryItem
            {
                TimeText = item.AddTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Result = item.TestValue,
                QText = flow != null
                    ? $"{flow.Value.ToString("0.##", CultureInfo.InvariantCulture)} {flow.Unit}".TrimEnd()
                    : "—",
                P2Text = p2 != null
                    ? p2.Value.ToString("0.##", CultureInfo.InvariantCulture)
                    : "—",
                EtaText = eta != null
                    ? eta.Value.ToString("0.##", CultureInfo.InvariantCulture)
                    : "—",
                VacuumText = vacuum != null
                    ? vacuum.Value.ToString("0.##", CultureInfo.InvariantCulture)
                    : "—",
                IsCurrent = string.Equals(item.RecId, record.RecId, StringComparison.OrdinalIgnoreCase),
                IsOk = string.Equals(item.TestValue, "OK", StringComparison.OrdinalIgnoreCase)
            });
        }

        HasSameSnRecords = SameSnRecords.Count > 0;
        if (truncated)
        {
            HasSameSnHint = true;
            SameSnHint = Loc.F("HdSameSnTruncated", "Showing only the latest {0} retests (this SN has more records).", maxShown);
        }
        else if (SameSnRecords.Count <= 1)
        {
            HasSameSnHint = true;
            SameSnHint = Loc.T("HdSingleTest", "This SN has only one test record.");
        }
    }

    private static bool IsTraceableSn(TestRecord record)
    {
        string sn = (record.Sn ?? string.Empty).Trim();
        if (sn.Length == 0) return false;
        if (string.Equals(sn, "NA", StringComparison.OrdinalIgnoreCase)) return false;
        return !string.Equals(sn, record.RecId, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnvironmentSourceLabel(string source) => source.ToLowerInvariant() switch
    {
        "sensor" => Loc.T("HdEnvSourceSensor", "传感器实测"),
        "default" => Loc.T("HdEnvSourceDefault", "配置默认值"),
        "mock" => Loc.T("HdEnvSourceMock", "模拟数据"),
        "mixed" => Loc.T("HdEnvSourceMixed", "传感器与配置默认值混合"),
        "invalid" => Loc.T("HdEnvSourceInvalid", "数据无效"),
        _ => source
    };

    private static string ItemLabel(string key) => key switch
    {
        QualityStatisticsKeys.ItemFlow => Loc.T("QaItemFlow", "Air flow"),
        QualityStatisticsKeys.ItemPower => Loc.T("QaItemPower", "Input power"),
        QualityStatisticsKeys.ItemCurrent => Loc.T("QaItemCurrent", "Open current"),
        QualityStatisticsKeys.ItemP2 => Loc.T("QaItemP2", "Suction power"),
        QualityStatisticsKeys.ItemEfficiency => Loc.T("QaItemEfficiency", "Efficiency"),
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Max vacuum"),
        _ => key
    };
}
