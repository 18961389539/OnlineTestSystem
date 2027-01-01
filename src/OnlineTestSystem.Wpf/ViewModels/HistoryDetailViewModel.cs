using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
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

/// <summary>详情页数据质量明细行：同屏显示原始值与处理后值。</summary>
public sealed class DetailQualitySampleRow
{
    public string Step { get; init; } = string.Empty;
    public string Stage { get; init; } = string.Empty;
    public int Sequence { get; init; }
    public string RawVoltageV { get; init; } = "—";
    public string ProcessedVoltageV { get; init; } = "—";
    public string RawPowerW { get; init; } = "—";
    public string ProcessedPowerW { get; init; } = "—";
    public string RawVacuumKpa { get; init; } = "—";
    public string ProcessedVacuumKpa { get; init; } = "—";
    public string Quality { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public bool IsAbnormal { get; init; }
}

/// <summary>详情页数据质量报警条目。</summary>
public sealed class DetailQualityAlarmItem
{
    public string Code { get; init; } = string.Empty;
    public string Signal { get; init; } = string.Empty;
    public string Severity { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string DisplayText => $"[{Severity}] {Code} ({Signal}): {Message}";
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
    public ObservableCollection<TestCurvePoint> VoltageCurve { get; } = new();
    public ObservableCollection<TestCurvePoint> VacuumCurve { get; } = new();
    public ObservableCollection<TestCurvePoint> PowerCurve { get; } = new();
    public ObservableCollection<TestStepRecord> StepRecords { get; } = new();
    public ObservableCollection<TestSample> AbnormalSamples { get; } = new();
    public ObservableCollection<DetailQualitySampleRow> QualitySamples { get; } = new();
    public ObservableCollection<DetailQualityAlarmItem> QualityAlarms { get; } = new();

    [ObservableProperty] private bool _hasRawCurve;
    [ObservableProperty] private string _rawCurveSummaryText = string.Empty;
    [ObservableProperty] private string _curveArchiveText = string.Empty;
    [ObservableProperty] private string _stepStabilitySummaryText = string.Empty;
    [ObservableProperty] private bool _hasAbnormalSamples;
    [ObservableProperty] private bool _hasDataQuality;
    [ObservableProperty] private string _dataQualitySummaryText = string.Empty;
    [ObservableProperty] private string _dataQualityParamsText = string.Empty;
    [ObservableProperty] private bool _hasComparison;
    [ObservableProperty] private string _comparisonTargetText = string.Empty;
    [ObservableProperty] private string _comparisonSummaryText = string.Empty;

    public TestRunComparison? Comparison { get; private set; }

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
    [ObservableProperty] private string _verdictText = string.Empty;
    [ObservableProperty] private string _verdictStatsText = string.Empty;
    [ObservableProperty] private bool _hasVerdictInfo;

    [ObservableProperty] private bool _hasEnvironment;
    [ObservableProperty] private bool _isEnvironmentDefault;
    [ObservableProperty] private string _environmentSourceText = string.Empty;
    [ObservableProperty] private string _environmentQualityText = string.Empty;
    [ObservableProperty] private string _environmentRawText = string.Empty;
    [ObservableProperty] private string _environmentUsedText = string.Empty;
    [ObservableProperty] private string _environmentSampledText = string.Empty;
    [ObservableProperty] private string _environmentMeetsRequirementText = string.Empty;
    [ObservableProperty] private bool _environmentMeetsRequirement;
    [ObservableProperty] private bool _hasEnvironmentMeetsRequirementInfo;
    [ObservableProperty] private bool _hasEnvironmentSampledInfo;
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
        VoltageCurve.Clear();
        VacuumCurve.Clear();
        PowerCurve.Clear();
        StepRecords.Clear();
        AbnormalSamples.Clear();
        QualitySamples.Clear();
        QualityAlarms.Clear();
        HasRawCurve = false;
        RawCurveSummaryText = string.Empty;
        CurveArchiveText = string.Empty;
        StepStabilitySummaryText = string.Empty;
        HasAbnormalSamples = false;
        HasDataQuality = false;
        DataQualitySummaryText = string.Empty;
        DataQualityParamsText = string.Empty;
        HasComparison = false;
        ComparisonTargetText = string.Empty;
        ComparisonSummaryText = string.Empty;
        Comparison = null;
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
            ResultText = string.IsNullOrWhiteSpace(record.TestVerdict)
                ? record.TestValue
                : VerdictLabel(record.TestVerdict);
            IsOk = string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase);
            IsNg = string.Equals(record.TestValue, "NG", StringComparison.OrdinalIgnoreCase);

            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            ct.ThrowIfCancellationRequested();
            if (version != _loadVersion) return;
            var items = _builder.BuildMeasuredItems(record);

            string verdictCode = snapshot?.TestVerdict ?? string.Empty;
            if (string.IsNullOrWhiteSpace(verdictCode)) verdictCode = record.TestVerdict;
            VerdictText = VerdictLabel(verdictCode);
            HasVerdictInfo = !string.IsNullOrWhiteSpace(VerdictText);
            VerdictStatsText = snapshot != null && HasVerdictInfo
                ? Loc.F("HdVerdictStats", "步骤 {0}/{1} · 判定项 {2}/{3} · 无效 {4} · 缺失 {5}",
                    snapshot.CompletedStepCount, snapshot.PlannedStepCount,
                    snapshot.ActualJudgementCount, snapshot.RequiredJudgementCount,
                    snapshot.InvalidMeasurementCount, snapshot.MissingJudgementCount)
                : string.Empty;

            LimitSourceText = snapshot != null
                ? Loc.T("HdLimitSnapshot", "Record snapshot")
                : Loc.T("HdNotRecorded", "Not recorded");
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

            // 按测试时冻结的来源/质量/原因判定环境数据可信度。
            // 注意：HasEnvironment 表示「有可展示的环境数值」，默认值也属于实际参与计算的数值；
            // IsEnvironmentDefault 只负责给出「已使用默认/混合值」的警示。
            string source = snapshot?.EnvironmentSource ?? string.Empty;
            string quality = snapshot?.EnvironmentQuality ?? string.Empty;
            string fallbackFields = snapshot?.EnvironmentFallbackFields ?? string.Empty;
            bool hasSource = !string.IsNullOrWhiteSpace(source);
            bool usesFallback = string.Equals(source, "Default", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(source, "Mixed", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(quality, nameof(EnvironmentDataQuality.Default), StringComparison.OrdinalIgnoreCase)
                                || string.Equals(quality, nameof(EnvironmentDataQuality.Mixed), StringComparison.OrdinalIgnoreCase)
                                || string.Equals(quality, nameof(EnvironmentDataQuality.Invalid), StringComparison.OrdinalIgnoreCase)
                                || !string.IsNullOrWhiteSpace(fallbackFields);
            HasEnvironment = (record.EnvTempC != 0 || record.EnvHumiRh != 0 || record.EnvPressureKpa != 0)
                             && snapshot != null
                             && (!string.IsNullOrWhiteSpace(source) || !string.IsNullOrWhiteSpace(quality));
            IsEnvironmentDefault = usesFallback;

            string sourceText = EnvironmentSourceLabel(source);
            if (!string.IsNullOrWhiteSpace(fallbackFields))
                sourceText += Loc.F("HdEnvFallbackFields", "（以下字段使用默认值：{0}）", fallbackFields);
            EnvironmentSourceText = hasSource
                ? Loc.F("HdEnvSourceFormat", "环境数据：{0}", sourceText)
                : Loc.T("HdEnvSourceUnknown", "环境数据：未记录");

            // 质量/原因可能是快照里的内部枚举名或原因码（Default / SensorNotConfigured 等），
            // 先经本地化映射再展示，避免「质量等级：Default · SensorNotConfigured」这类内部码外露。
            string qualityText = EnvironmentReasonText.ForQualityDisplay(quality, snapshot?.EnvironmentReasonCode);
            if (string.IsNullOrWhiteSpace(qualityText))
                qualityText = Loc.T("HdNotRecorded", "未记录");
            EnvironmentQualityText = Loc.F("HdEnvQualityFormat", "质量等级：{0}", qualityText);

            EnvironmentRawText = Loc.F("HdEnvRawFormat", "原始值：T {0} / H {1} / P {2}",
                FormatNullable(snapshot?.EnvironmentRawTempC, "0.0", "°C"),
                FormatNullable(snapshot?.EnvironmentRawHumidityRh, "0.0", "%RH"),
                FormatNullable(snapshot?.EnvironmentRawPressureKpa, "0.0", "kPa"));
            EnvironmentUsedText = Loc.F("HdEnvUsedFormat", "参与计算：T {0} / H {1} / P {2}",
                record.EnvTempC.ToString("0.0", CultureInfo.InvariantCulture) + " °C",
                record.EnvHumiRh.ToString("0.0", CultureInfo.InvariantCulture) + " %RH",
                record.EnvPressureKpa.ToString("0.0", CultureInfo.InvariantCulture) + " kPa");

            string sensor = snapshot?.EnvironmentSensorId ?? string.Empty;
            DateTimeOffset? sampledAt = snapshot?.EnvironmentSampledAt;
            HasEnvironmentSampledInfo = !string.IsNullOrWhiteSpace(sensor) || sampledAt.HasValue;
            EnvironmentSampledText = string.Join(" · ", new[]
            {
                string.IsNullOrWhiteSpace(sensor)
                    ? string.Empty
                    : Loc.F("HdEnvSensorFormat", "传感器：{0}", sensor),
                sampledAt.HasValue
                    ? Loc.F("HdEnvSampledFormat", "采集时间：{0}",
                        sampledAt.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                    : string.Empty
            }.Where(x => x.Length > 0));

            EnvironmentMeetsRequirement = snapshot?.EnvironmentMeetsRequirement == true;
            EnvironmentMeetsRequirementText = snapshot?.EnvironmentMeetsRequirement switch
            {
                true => Loc.T("HdEnvMeetsRecipe", "满足配方环境要求"),
                false => Loc.T("HdEnvNotMeetRecipe", "不满足配方环境要求"),
                _ => string.Empty
            };
            HasEnvironmentMeetsRequirementInfo = !string.IsNullOrWhiteSpace(EnvironmentMeetsRequirementText);

            TemperatureText = HasEnvironment
                ? record.EnvTempC.ToString("0.0", CultureInfo.InvariantCulture) + " °C"
                : "—";
            HumidityText = HasEnvironment
                ? record.EnvHumiRh.ToString("0.0", CultureInfo.InvariantCulture) + " %RH"
                : "—";
            PressureText = HasEnvironment
                ? record.EnvPressureKpa.ToString("0.0", CultureInfo.InvariantCulture) + " kPa"
                : "—";

            // 一次调用合并同 SN 复测链、当前运行数据与对比运行，共用同一个 DbContext。
            const int maxSameSnShown = 50;
            bool traceable = QualityRecordData.HasTraceableSerialNumber(record);
            var bundle = await _repo.GetHistoryDetailBundleAsync(
                record,
                sameSnMaxRows: traceable ? maxSameSnShown + 1 : 0,
                ct);
            ct.ThrowIfCancellationRequested();
            if (version != _loadVersion) return;

            PopulateSameSn(record, traceable, bundle.SameSnRecords, maxSameSnShown);
            if (bundle.RunData != null)
            {
                PopulateRawCurve(bundle.RunData);
                PopulateComparison(bundle.RunData, bundle.ComparisonRunData);
            }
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

    private void PopulateRawCurve(TestRunData data)
    {
        HasRawCurve = true;
        foreach (var sample in data.Samples)
        {
            var point = new TestCurvePoint(
                sample.Step, sample.Stage, sample.Sequence, sample.ElapsedMs,
                sample.VoltageV, sample.CurrentA, sample.PowerW, sample.FrequencyHz,
                sample.VacuumKpa, sample.FlowLps, sample.InletEfficiencyPct,
                sample.Quality, sample.QualityReason);
            if (sample.VoltageV.HasValue) VoltageCurve.Add(point);
            if (sample.VacuumKpa.HasValue) VacuumCurve.Add(point);
            if (sample.PowerW.HasValue) PowerCurve.Add(point);
            if (!string.Equals(sample.Quality, "Ok", StringComparison.OrdinalIgnoreCase))
                AbnormalSamples.Add(sample);
        }

        HasAbnormalSamples = AbnormalSamples.Count > 0;
        foreach (var step in data.Steps)
            StepRecords.Add(step);
        PopulateDataQuality(data);

        RawCurveSummaryText = Loc.F(
            "HdRawCurveSummary",
            "Samples: {0} (abnormal {1}) · archive {2} bytes",
            data.Run.SampleCount, data.Run.AbnormalSampleCount, data.Run.ArchiveBytes);
        CurveArchiveText = string.IsNullOrWhiteSpace(data.Run.ArchivePath)
            ? Loc.T("HdArchiveNone", "Archive not saved")
            : Loc.F("HdArchiveInfo", "Archive: {0} · {1} bytes · SHA256 {2}",
                data.Run.ArchivePath, data.Run.ArchiveBytes, ShortHash(data.Run.ArchiveSha256));
        StepStabilitySummaryText = string.Join(" | ", data.Steps.Select(s => Loc.F(
            "HdStepStabilityItem",
            "{0}: {1} ms, stable {2} ms ({3})",
            s.Step, s.DurationMs, s.StabilityElapsedMs, s.StabilityMode)));

    }

    private void PopulateComparison(TestRunData data, TestRunData? other)
    {
        if (other == null) return;

        Comparison = TestRunComparer.Compare(data, other);
        HasComparison = true;
        ComparisonTargetText = Loc.F(
            "HdCompareTarget", "Compared with {0} ({1}) · {2}",
            other.Run.Sn, other.Run.TestValue, other.Run.RecId);
        ComparisonSummaryText = Loc.F(
            "HdCompareSummary",
            "Voltage mean {0:0.##}/{1:0.##} V (max Δ {2:0.##} V) · Power mean {3:0.##}/{4:0.##} W (max Δ {5:0.##} W) · Vacuum mean {6:0.##}/{7:0.##} kPa (max Δ {8:0.##} kPa)",
            Comparison.MeanVoltageA ?? 0, Comparison.MeanVoltageB ?? 0, Comparison.MaxVoltageDeltaV ?? 0,
            Comparison.MeanPowerA ?? 0, Comparison.MeanPowerB ?? 0, Comparison.MaxPowerDeltaW ?? 0,
            Comparison.MeanVacuumA ?? 0, Comparison.MeanVacuumB ?? 0, Comparison.MaxVacuumDeltaKpa ?? 0);
    }

    private void PopulateDataQuality(TestRunData data)
    {
        var report = data.DataQuality ?? DataQualityReportJson.Deserialize(data.Calculation?.DataQualityJson);

        QualitySamples.Clear();
        foreach (var sample in data.Samples)
        {
            string reason = string.Join(" | ", new[] { sample.QualityReason, sample.DiscardReason }
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal));
            bool abnormal = !string.Equals(sample.Quality, "Ok", StringComparison.OrdinalIgnoreCase)
                            || sample.Discarded
                            || !string.IsNullOrWhiteSpace(sample.DataQualityFlags);
            bool hasProcessed = sample.ProcessedVoltageV.HasValue
                                || sample.ProcessedCurrentA.HasValue
                                || sample.ProcessedPowerW.HasValue
                                || sample.ProcessedPressureKpa.HasValue
                                || sample.ProcessedVacuumKpa.HasValue;
            if (!abnormal && !hasProcessed) continue;

            QualitySamples.Add(new DetailQualitySampleRow
            {
                Step = sample.Step,
                Stage = sample.Stage,
                Sequence = sample.Sequence,
                RawVoltageV = FormatNumber(sample.VoltageV),
                ProcessedVoltageV = FormatNumber(sample.ProcessedVoltageV),
                RawPowerW = FormatNumber(sample.PowerW),
                ProcessedPowerW = FormatNumber(sample.ProcessedPowerW),
                RawVacuumKpa = FormatNumber(sample.VacuumKpa ?? sample.RawPressureKpa),
                ProcessedVacuumKpa = FormatNumber(sample.ProcessedVacuumKpa ?? sample.ProcessedPressureKpa),
                Quality = sample.Discarded ? $"{sample.Quality}(discarded)" : sample.Quality,
                Reason = reason,
                IsAbnormal = abnormal
            });
        }

        QualityAlarms.Clear();
        if (report != null)
        {
            HasDataQuality = true;
            int rejected = report.Steps.Sum(s => s.Series.Sum(x => x.RejectedCount));
            DataQualitySummaryText = Loc.F(
                "HdDataQualitySummary",
                "Method: {0} · valid judgement: {1} · rejected samples: {2} · alarms: {3}",
                report.FormalMethod,
                report.IsValidJudgement ? "Yes" : "No",
                rejected,
                report.Alarms.Count);
            var o = report.Options;
            DataQualityParamsText = Loc.F(
                "HdDataQualityParams",
                "medianWindow={0}, trim={1}, MAD={2}, rollingWindow={3}, rollingStd%={4}, slope%={5}, maxIdentical={6}, maxOutliers={7}, duplicateMs={8}, staleMs={9}",
                o.MedianWindowSize,
                o.TrimFraction.ToString("0.###", CultureInfo.InvariantCulture),
                o.MadThreshold.ToString("0.###", CultureInfo.InvariantCulture),
                o.RollingWindowSize,
                o.RollingStdThresholdPct.ToString("0.###", CultureInfo.InvariantCulture),
                o.SlopeThresholdPctPerSample.ToString("0.###", CultureInfo.InvariantCulture),
                o.MaxConsecutiveIdentical,
                o.MaxConsecutiveOutliers,
                o.TimestampDuplicateWindowMs.ToString("0.##", CultureInfo.InvariantCulture),
                o.TimestampStaleAfterMs.ToString("0.##", CultureInfo.InvariantCulture));
            foreach (var alarm in report.Alarms)
            {
                QualityAlarms.Add(new DetailQualityAlarmItem
                {
                    Code = alarm.Code,
                    Signal = alarm.Signal,
                    Severity = alarm.Severity,
                    Message = alarm.Message,
                    Detail = alarm.Detail
                });
            }
        }
        else if (QualitySamples.Count > 0)
        {
            HasDataQuality = true;
        }
    }

    private static string FormatNumber(double? value)
        => value.HasValue && double.IsFinite(value.Value)
            ? value.Value.ToString("0.###", CultureInfo.InvariantCulture)
            : "—";

    private static string ShortHash(string? hash)
        => string.IsNullOrWhiteSpace(hash) ? "—" : hash.Length <= 12 ? hash : hash[..12] + "…";

    private void PopulateSameSn(
        TestRecord record,
        bool traceable,
        IReadOnlyList<TestRecord> list,
        int maxShown)
    {
        if (!traceable)
        {
            HasSameSnHint = true;
            SameSnHint = Loc.T(
                "HdSnUntraceable",
                "Barcode is not enabled for this record; retests cannot be linked by SN.");
            return;
        }

        // 多取一条用于判断是否存在被截断的更旧记录，避免静默截断。
        bool truncated = list.Count > maxShown;
        foreach (var item in list.Take(maxShown))
        {
            // 用与报告一致的测量项解析，未启用的步骤显示“—”，而不是把 0 当成实测值。
            var items = _builder.BuildMeasuredItems(item);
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

    private static string FormatNullable(double? value, string format, string unit)
        => value.HasValue
            ? value.Value.ToString(format, CultureInfo.InvariantCulture) + " " + unit
            : "—";

    private static string VerdictLabel(string verdict) => verdict switch
    {
        nameof(TestVerdict.Passed) => "OK",
        nameof(TestVerdict.Failed) => "NG",
        nameof(TestVerdict.NotTested) => Loc.T("TxtVerdictMeasurementOnly", "仅测量"),
        nameof(TestVerdict.Invalid) => Loc.T("TxtVerdictInvalid", "数据无效"),
        nameof(TestVerdict.Incomplete) => Loc.T("TxtVerdictIncomplete", "未完成"),
        nameof(TestVerdict.EquipmentError) => Loc.T("TxtVerdictEquipmentError", "设备错误"),
        _ => string.Empty
    };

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
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaItemVacuum", "Full Closed Vacuum"),
        // 报告构建器生成的全开/全闭派生项：详情页不能直接显示内部键名（OpenVacuum / VacPower …）
        "OpenVacuum" => Loc.T("HdItemOpenVacuum", "Open vacuum"),
        "OpenP2" => Loc.T("HdItemOpenP2", "Open suction power"),
        "OpenEta" => Loc.T("HdItemOpenEta", "Open inlet efficiency"),
        "VacPower" => Loc.T("HdItemVacPower", "Full-closed power"),
        "VacCurrent" => Loc.T("HdItemVacCurrent", "Full-closed current"),
        "VacQ" => Loc.T("HdItemVacQ", "Full-closed air flow"),
        "VacP2" => Loc.T("HdItemVacP2", "Full-closed suction power"),
        "VacEta" => Loc.T("HdItemVacEta", "Full-closed inlet efficiency"),
        "AirWatts" => Loc.T("HdItemAirWatts", "Air watts"),
        _ => key
    };
}
