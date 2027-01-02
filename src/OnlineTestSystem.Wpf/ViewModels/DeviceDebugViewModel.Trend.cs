using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 设备调试页：实时趋势曲线、CSV 导出、调试会话录制（操作事件 + 采样）。
/// </summary>
public partial class DeviceDebugViewModel
{
    private const int MaxTrendSamples = 600;
    private readonly List<DebugTrendSample> _trendSamples = new();
    private readonly List<DebugSessionEntry> _sessionEntries = new();

    public ObservableCollection<double> TrendValues { get; } = new();
    public IReadOnlyList<DebugTrendMetricOption> TrendMetrics { get; private set; } = Array.Empty<DebugTrendMetricOption>();

    [ObservableProperty] private DebugTrendMetricOption? _selectedTrendMetric;
    [ObservableProperty] private string _trendStatsText = string.Empty;
    [ObservableProperty] private bool _isSessionRecording;
    [ObservableProperty] private string _sessionSummaryText = string.Empty;
    [ObservableProperty] private bool _hasSessionEntries;

    partial void OnSelectedTrendMetricChanged(DebugTrendMetricOption? value) => RefreshTrendSeries();

    partial void OnIsSessionRecordingChanged(bool value)
    {
        if (value)
        {
            _sessionEntries.Clear();
            _sessionEntries.Add(new DebugSessionEntry(
                DateTime.Now, true, Loc.T("MsgDebugSessionStarted", "Session recording started"), null));
        }
        else if (_sessionEntries.Count > 0)
        {
            _sessionEntries.Add(new DebugSessionEntry(
                DateTime.Now, true, Loc.T("MsgDebugSessionStopped", "Session recording stopped"), null));
        }
        UpdateSessionSummary();
    }

    private void InitializeTrend()
    {
        TrendMetrics = new[]
        {
            new DebugTrendMetricOption("pressure", Loc.T("DebugTrendPressure", "Pressure"), "kPa", s => s.PressureKpa),
            new DebugTrendMetricOption("temperature", Loc.T("DebugTrendTemperature", "Temperature"), "°C", s => s.TemperatureC),
            new DebugTrendMetricOption("humidity", Loc.T("DebugTrendHumidity", "Humidity"), "%RH", s => s.HumidityPct),
            new DebugTrendMetricOption("atmosphere", Loc.T("DebugTrendAtmosphere", "Atmospheric pressure"), "kPa", s => s.AtmosphericPressureKpa),
            new DebugTrendMetricOption("voltage", Loc.T("DebugTrendVoltage", "Voltage"), "V", s => s.VoltageV),
            new DebugTrendMetricOption("current", Loc.T("DebugTrendCurrent", "Current"), "A", s => s.CurrentA),
            new DebugTrendMetricOption("power", Loc.T("DebugTrendPower", "Power"), "W", s => s.PowerW),
            new DebugTrendMetricOption("frequency", Loc.T("DebugTrendFrequency", "Frequency"), "Hz", s => s.FrequencyHz),
            new DebugTrendMetricOption("psu_voltage", Loc.T("DebugTrendPsuVoltage", "PSU voltage"), "V", s => s.PsuVoltageV),
            new DebugTrendMetricOption("psu_current", Loc.T("DebugTrendPsuCurrent", "PSU current"), "A", s => s.PsuCurrentA),
            new DebugTrendMetricOption("ac_voltage", Loc.T("DebugTrendAcVoltage", "HEC-1110 voltage"), "V", s => s.AcVoltageV),
            new DebugTrendMetricOption("ac_frequency", Loc.T("DebugTrendAcFrequency", "HEC-1110 frequency"), "Hz", s => s.AcFrequencyHz),
            new DebugTrendMetricOption("ac_current", Loc.T("DebugTrendAcCurrent", "HEC-1110 current"), "A", s => s.AcCurrentA)
        };
        SelectedTrendMetric = TrendMetrics[0];
        RefreshTrendSeries();
        UpdateSessionSummary();
    }

    /// <summary>抓取当前全部仪表的最近一次有效读数，写入趋势缓冲；会话录制中同时写入会话条目。</summary>
    internal void CaptureSample()
    {
        var sample = new DebugTrendSample(
            DateTime.Now,
            _pressureKpa,
            _temperatureC,
            _humidityPct,
            _atmosphericPressureKpa,
            _voltageV,
            _currentA,
            _powerW,
            _frequencyHz,
            _psuVoltageV,
            _psuCurrentA,
            _psuOutputOn,
            _acVoltageV,
            _acFrequencyHz,
            _acCurrentA,
            _acOutputOn,
            CurrentInputMask(),
            CurrentOutputMask());

        _trendSamples.Add(sample);
        if (_trendSamples.Count > MaxTrendSamples) _trendSamples.RemoveAt(0);
        RefreshTrendSeries();

        if (IsSessionRecording)
        {
            _sessionEntries.Add(new DebugSessionEntry(sample.Time, false, string.Empty, sample));
            UpdateSessionSummary();
        }
    }

    internal void RecordOperation(string text)
    {
        if (!IsSessionRecording) return;
        _sessionEntries.Add(new DebugSessionEntry(DateTime.Now, true, text, null));
        UpdateSessionSummary();
    }

    private int? CurrentInputMask()
    {
        if (!_hw.IO.IsConnected) return null;
        int mask = 0;
        var states = GetInputStates();
        for (int i = 0; i < states.Length; i++)
            if (states[i] == DebugChannelState.On) mask |= 1 << i;
        return mask;
    }

    private int? CurrentOutputMask()
    {
        if (!_hw.IO.IsConnected) return null;
        int mask = 0;
        var states = GetOutputStates();
        for (int i = 0; i < states.Length; i++)
            if (states[i] == DebugChannelState.On) mask |= 1 << i;
        return mask;
    }

    private void RefreshTrendSeries()
    {
        TrendValues.Clear();
        var metric = SelectedTrendMetric;
        if (metric == null)
        {
            TrendStatsText = string.Empty;
            return;
        }

        double min = double.MaxValue, max = double.MinValue, latest = 0;
        int count = 0;
        foreach (var sample in _trendSamples)
        {
            if (metric.Selector(sample) is not { } value || !double.IsFinite(value)) continue;
            TrendValues.Add(value);
            if (value < min) min = value;
            if (value > max) max = value;
            latest = value;
            count++;
        }

        TrendStatsText = count == 0
            ? Loc.T("MsgDebugTrendNoData", "No trend data yet. Read instruments or enable live refresh.")
            : Loc.F("MsgDebugTrendStats", "Points {0} · Min {1:0.###} · Max {2:0.###} · Latest {3:0.###} {4}",
                count, min, max, latest, metric.Unit);
    }

    [RelayCommand]
    private void ExportTrendCsv()
    {
        if (_trendSamples.Count == 0)
        {
            SetNotice(Loc.T("MsgDebugNoDataToExport", "No data to export."), DebugNoticeSeverity.Warning);
            return;
        }
        ExportCsvFile(BuildTrendCsv(), "debug-trend");
    }

    [RelayCommand]
    private void ClearTrend()
    {
        _trendSamples.Clear();
        RefreshTrendSeries();
    }

    [RelayCommand]
    private void ExportSessionCsv()
    {
        if (_sessionEntries.Count == 0)
        {
            SetNotice(Loc.T("MsgDebugNoDataToExport", "No data to export."), DebugNoticeSeverity.Warning);
            return;
        }
        ExportCsvFile(BuildSessionCsv(), "debug-session");
    }

    [RelayCommand]
    private void ClearSession()
    {
        _sessionEntries.Clear();
        UpdateSessionSummary();
    }

    private void UpdateSessionSummary()
    {
        HasSessionEntries = _sessionEntries.Count > 0;
        SessionSummaryText = IsSessionRecording
            ? Loc.F("MsgDebugSessionRecording", "Recording: {0} item(s)", _sessionEntries.Count)
            : Loc.F("MsgDebugSessionStoppedSummary", "Not recording: {0} item(s)", _sessionEntries.Count);
    }

    public string BuildTrendCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine(TrendCsvHeader());
        foreach (var sample in _trendSamples)
            sb.AppendLine(SampleCsvRow(sample));
        return sb.ToString();
    }

    public string BuildSessionCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Time,Kind,Detail," + SampleCsvHeader());
        foreach (var entry in _sessionEntries)
        {
            string time = entry.Time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            if (entry.IsEvent)
            {
                sb.AppendLine($"{time},EVENT,{CsvEscape(entry.Detail)},{string.Join(",", Enumerable.Repeat(string.Empty, 17))}");
            }
            else if (entry.Sample is { } sample)
            {
                sb.AppendLine($"{time},SAMPLE,,{SampleCsvRow(sample, includeTime: false)}");
            }
        }
        return sb.ToString();
    }

    private static string TrendCsvHeader() => "Time," + SampleCsvHeader();

    private static string SampleCsvHeader() =>
        "Pressure_kPa,Temperature_C,Humidity_pctRH,AtmosphericPressure_kPa,Voltage_V,Current_A,Power_W,Frequency_Hz," +
        "PsuVoltage_V,PsuCurrent_A,PsuOutputOn,AcVoltage_V,AcFrequency_Hz,AcCurrent_A,AcOutputOn,IoInputMask,IoOutputMask";

    private static string SampleCsvRow(DebugTrendSample sample, bool includeTime = true)
    {
        var values = new[]
        {
            Num(sample.PressureKpa),
            Num(sample.TemperatureC),
            Num(sample.HumidityPct),
            Num(sample.AtmosphericPressureKpa),
            Num(sample.VoltageV),
            Num(sample.CurrentA),
            Num(sample.PowerW),
            Num(sample.FrequencyHz),
            Num(sample.PsuVoltageV),
            Num(sample.PsuCurrentA),
            sample.PsuOutputOn is { } psuOn ? (psuOn ? "ON" : "OFF") : string.Empty,
            Num(sample.AcVoltageV),
            Num(sample.AcFrequencyHz),
            Num(sample.AcCurrentA),
            sample.AcOutputOn is { } acOn ? (acOn ? "ON" : "OFF") : string.Empty,
            sample.IoInputMask is { } inMask ? $"0x{inMask:X4}" : string.Empty,
            sample.IoOutputMask is { } outMask ? $"0x{outMask:X4}" : string.Empty
        };
        string row = string.Join(",", values);
        if (!includeTime) return row;
        return sample.Time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "," + row;

        static string Num(double? value)
            => value is { } v && double.IsFinite(v)
                ? v.ToString("0.###", CultureInfo.InvariantCulture)
                : string.Empty;
    }
}
