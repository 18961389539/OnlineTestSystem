using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class SystemSettingsViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly HardwareManager? _hardware;
    private readonly SerialDeviceDetector _detector;
    private readonly LabelPrintService? _labelPrinter;
    private readonly AuditLogger? _audit;
    private readonly HashSet<string> _detectedPorts = new(StringComparer.OrdinalIgnoreCase);
    private bool _isLoading;

    public ObservableCollection<string> AvailablePorts { get; } = new();
    public ObservableCollection<string> AvailablePrinters { get; } = new();

    public sealed record PortStatus(string Text, Brush Brush);

    [ObservableProperty] private bool _useMockHardware;
    [ObservableProperty] private string _com4I4D = "COM1";
    [ObservableProperty] private string _com871XC = "COM2";
    [ObservableProperty] private string _com218A = "COM3";
    [ObservableProperty] private string _comDwsp = "COM4";
    [ObservableProperty] private bool _enableTempHumiSensor;
    [ObservableProperty] private string _selectedLanguage = "en-US";
    [ObservableProperty] private string _labelPrinterName = string.Empty;
    [ObservableProperty] private bool _isResultSoundEnabled = App.IsResultSoundEnabled;

    partial void OnIsResultSoundEnabledChanged(bool value) => App.SetResultSoundEnabled(value);

    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private Brush _statusNoticeBrush = Brushes.Gray;
    [ObservableProperty] private PortStatus _com4I4DStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _com871XCStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _com218AStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _comDwspStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private string _portValidationMessage = string.Empty;
    [ObservableProperty] private Brush _portValidationBrush = Brushes.Gray;
    [ObservableProperty] private string _connectionSummary = string.Empty;
    [ObservableProperty] private string _connectionErrorTip = string.Empty;
    [ObservableProperty] private Brush _connectionSummaryBrush = Brushes.Gray;
    [ObservableProperty] private bool _isAutoDetecting;
    [ObservableProperty] private string _autoDetectSummary = string.Empty;
    [ObservableProperty] private Brush _autoDetectSummaryBrush = Brushes.Gray;

    public bool HasAutoDetectSummary => !string.IsNullOrWhiteSpace(AutoDetectSummary);
    partial void OnAutoDetectSummaryChanged(string value) => OnPropertyChanged(nameof(HasAutoDetectSummary));

    [ObservableProperty] private int _selectedCategoryIndex;
    [ObservableProperty] private string _detectedPortsSummary = string.Empty;
    [ObservableProperty] private string _portOverviewState = "Ok";
    [ObservableProperty] private string _overviewBadgeText = string.Empty;
    [ObservableProperty] private string _readyDevicesFractionText = "0 / 4";
    [ObservableProperty] private double _readyDevicesRatio;
    [ObservableProperty] private bool _hasDevicesIssue;
    [ObservableProperty] private bool _hasPortValidationMessage;
    [ObservableProperty] private string _currentModeText = string.Empty;
    [ObservableProperty] private string _currentLanguageText = string.Empty;
    [ObservableProperty] private string _currentThemeText = string.Empty;
    [ObservableProperty] private string _currentPrinterText = string.Empty;

    public bool IsDirty { get; private set; }

    public SystemSettingsViewModel(
        OnlineTestRepository repo,
        HardwareManager? hardware = null,
        LabelPrintService? labelPrinter = null,
        AuditLogger? audit = null,
        SerialDeviceDetector? detector = null)
    {
        _repo = repo;
        _hardware = hardware;
        _detector = detector ?? hardware?.Detector ?? new SerialDeviceDetector();
        _labelPrinter = labelPrinter;
        _audit = audit;

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Com4I4D) or nameof(Com871XC) or nameof(Com218A)
                or nameof(ComDwsp) or nameof(EnableTempHumiSensor) or nameof(UseMockHardware))
            {
                RefreshPortDiagnostics();
            }
            else if (e.PropertyName is nameof(SelectedLanguage) or nameof(LabelPrinterName))
            {
                RefreshOverviewMetadata();
            }

            if (!_isLoading && e.PropertyName is not (
                nameof(StatusNotice) or nameof(StatusNoticeBrush) or
                nameof(PortValidationMessage) or nameof(PortValidationBrush) or
                nameof(ConnectionSummary) or nameof(ConnectionErrorTip) or nameof(ConnectionSummaryBrush) or
                nameof(Com4I4DStatus) or nameof(Com871XCStatus) or nameof(Com218AStatus) or nameof(ComDwspStatus) or
                nameof(SelectedCategoryIndex) or nameof(DetectedPortsSummary) or
                nameof(PortOverviewState) or nameof(OverviewBadgeText) or
                nameof(ReadyDevicesFractionText) or nameof(ReadyDevicesRatio) or
                nameof(HasDevicesIssue) or nameof(HasPortValidationMessage) or
                nameof(CurrentModeText) or nameof(CurrentLanguageText) or
                nameof(CurrentThemeText) or nameof(CurrentPrinterText) or
                nameof(IsAutoDetecting) or nameof(AutoDetectSummary) or nameof(HasAutoDetectSummary)
                or nameof(AutoDetectSummaryBrush) or
                nameof(IsResultSoundEnabled) or nameof(IsDirty)))
            {
                IsDirty = true;
                OnPropertyChanged(nameof(IsDirty));
            }
        };
    }

    public async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            var runtime = await _repo.GetRuntimeSettingsAsync();
            UseMockHardware = runtime.UseMockHardware;
            Com4I4D = runtime.Com4I4D;
            Com871XC = runtime.Com871XC;
            Com218A = runtime.Com218A;
            ComDwsp = runtime.ComDwsp;
            EnableTempHumiSensor = runtime.EnableTempHumiSensor;
            SelectedLanguage = runtime.Language;
            LabelPrinterName = runtime.LabelPrinterName ?? string.Empty;

            RefreshDetectedPorts();
            RefreshPrinters();
            RefreshPortDiagnostics();
            var detected = _hardware?.LastAutoDetectSummary;
            if (!string.IsNullOrWhiteSpace(detected))
            {
                AutoDetectSummary = Loc.F("MsgRuntimeAutoDetected", "Effective auto-detected parameters: {0}", detected);
                AutoDetectSummaryBrush = OkBrush;
            }
            IsDirty = false;
            OnPropertyChanged(nameof(IsDirty));
        }
        finally
        {
            _isLoading = false;
        }
    }

    public async Task DiscardChangesAsync() => await LoadAsync();

    public bool ValidatePortSettings(out string error)
    {
        if (UseMockHardware)
        {
            error = string.Empty;
            return true;
        }

        var bad = CheckPorts().FirstOrDefault(c => c.State is "Empty" or "Invalid" or "Duplicate");
        if (bad == null)
        {
            error = string.Empty;
            return true;
        }

        error = bad.State switch
        {
            "Empty" => Loc.F("ValPortEmpty", "{0}: serial port is not configured.", bad.Device),
            "Invalid" => Loc.F("ValPortInvalid", "{0}: invalid port name '{1}'.", bad.Device, bad.Port),
            _ => Loc.F("ValPortDuplicate", "{0}: port '{1}' is already used by {2}.", bad.Device, bad.Port, bad.Detail ?? string.Empty)
        };
        return false;
    }

    [RelayCommand]
    public async Task<bool> SaveAsync()
    {
        if (!ValidatePortSettings(out var portError))
        {
            ShowValidationNotice(portError);
            return false;
        }

        var before = await _repo.GetRuntimeSettingsAsync();
        var current = await _repo.GetRuntimeSettingsAsync();
        ApplyFieldsTo(current);
        var audit = _audit?.Create(AuditActions.SaveRuntimeSettings, "runtime_settings", before, current);

        try
        {
            await _repo.SaveRuntimeSettingsWithAuditAsync(current, audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save system settings failed");
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
            return false;
        }

        IsDirty = false;
        OnPropertyChanged(nameof(IsDirty));
        SetStatusNotice(Loc.T("MsgSystemSettingsSaved", "System settings saved."));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    public void ShowValidationNotice(string message) => SetStatusNotice(message, isError: true);

    private void ApplyFieldsTo(AppRuntimeSettings settings)
    {
        settings.UseMockHardware = UseMockHardware;
        settings.Com4I4D = Com4I4D.Trim();
        settings.Com871XC = Com871XC.Trim();
        settings.Com218A = Com218A.Trim();
        settings.ComDwsp = ComDwsp.Trim();
        settings.EnableTempHumiSensor = EnableTempHumiSensor;
        settings.Language = SelectedLanguage;
        settings.LabelPrinterName = LabelPrinterName.Trim();
    }

    [RelayCommand]
    public void RefreshPrinters()
    {
        if (_labelPrinter == null) return;

        string current = LabelPrinterName;
        var printers = _labelPrinter.GetInstalledPrinters();

        AvailablePrinters.Clear();
        foreach (var name in printers) AvailablePrinters.Add(name);

        if (!string.IsNullOrWhiteSpace(current)
            && !AvailablePrinters.Any(x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase)))
        {
            AvailablePrinters.Insert(0, current);
        }
    }

    private static Brush OkBrush => ThemeBrush.Get("Brush.Pass", 0xFF0072B2);
    private static Brush WarnBrush => ThemeBrush.Get("Brush.Warning", 0xFFB45309);
    private static Brush ErrorBrush => ThemeBrush.Get("Brush.Fail", 0xFFD55E00);
    private static Brush IdleBrush => ThemeBrush.Get("Brush.TextDisabled", 0xFF6B7280);

    private sealed record PortCheck(string Device, string Port, string State, string? Detail);

    private static bool IsValidPortName(string port) =>
        (port.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
         && int.TryParse(port[3..], out var n) && n > 0)
        || port.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsPort(IEnumerable<string> source, string port) =>
        source.Any(x => string.Equals(x, port, StringComparison.OrdinalIgnoreCase));

    private List<PortCheck> CheckPorts()
    {
        var result = new List<PortCheck>(4);
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var defs = new (string Device, string Value, bool Required)[]
        {
            ("4I4D", Com4I4D, true),
            ("871XC", Com871XC, true),
            ("218A", Com218A, true),
            ("BDSWL", ComDwsp, EnableTempHumiSensor)
        };

        foreach (var (device, value, required) in defs)
        {
            if (!required)
            {
                result.Add(new PortCheck(device, string.Empty, "Disabled", null));
                continue;
            }

            var port = (value ?? string.Empty).Trim();
            if (port.Length == 0)
            {
                result.Add(new PortCheck(device, port, "Empty", null));
                continue;
            }
            if (!IsValidPortName(port))
            {
                result.Add(new PortCheck(device, port, "Invalid", null));
                continue;
            }
            if (owners.TryGetValue(port, out var first))
            {
                result.Add(new PortCheck(device, port, "Duplicate", first));
                continue;
            }

            owners[port] = device;
            result.Add(new PortCheck(device, port, _detectedPorts.Contains(port) ? "Ok" : "Missing", null));
        }
        return result;
    }

    private PortStatus StatusFor(PortCheck check) => check.State switch
    {
        "Ok" => new PortStatus(Loc.T("PortStatusOk", "✓ available"), OkBrush),
        "Missing" => new PortStatus(Loc.T("PortStatusMissing", "! not detected"), WarnBrush),
        "Empty" => new PortStatus(Loc.T("PortStatusEmpty", "✗ not configured"), ErrorBrush),
        "Invalid" => new PortStatus(Loc.T("PortStatusInvalid", "✗ invalid name"), ErrorBrush),
        "Duplicate" => new PortStatus(Loc.F("PortStatusDuplicate", "✗ duplicate of {0}", check.Detail ?? string.Empty), ErrorBrush),
        _ => new PortStatus(Loc.T("PortStatusDisabled", "— disabled"), IdleBrush)
    };

    private bool RefreshDetectedPorts()
    {
        string[] detected;
        var succeeded = true;
        try
        {
            detected = SerialPort.GetPortNames();
        }
        catch (Exception ex)
        {
            detected = Array.Empty<string>();
            succeeded = false;
            SetStatusNotice(Loc.F("MsgPortEnumFailed", "Failed to enumerate serial ports: {0}", ex.Message), isError: true);
        }

        _detectedPorts.Clear();
        foreach (var port in detected)
            if (!string.IsNullOrWhiteSpace(port)) _detectedPorts.Add(port.Trim());

        var configured = new[] { Com4I4D, Com871XC, Com218A, ComDwsp }
            .Where(port => !string.IsNullOrWhiteSpace(port))
            .Select(port => port.Trim())
            .ToArray();

        AvailablePorts.Clear();
        foreach (var port in _detectedPorts.OrderBy(port => port, StringComparer.OrdinalIgnoreCase))
            if (!ContainsPort(AvailablePorts, port)) AvailablePorts.Add(port);
        foreach (var port in configured)
            if (!ContainsPort(AvailablePorts, port)) AvailablePorts.Add(port);
        foreach (var fallback in new[] { "COM1", "COM2", "COM3", "COM4", "COM5", "COM6" })
            if (!ContainsPort(AvailablePorts, fallback)) AvailablePorts.Add(fallback);

        return succeeded;
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        if (UseMockHardware)
        {
            RefreshPortDiagnostics();
            SetStatusNotice(Loc.T("MsgMockPortsRefreshed", "Mock hardware is active; no serial port scan is needed."));
            return;
        }

        var succeeded = RefreshDetectedPorts();
        RefreshPortDiagnostics();
        if (succeeded)
            SetStatusNotice(Loc.F("MsgPortsRefreshed", "Serial ports refreshed: {0} detected.", _detectedPorts.Count));
    }

    /// <summary>
    /// 只读探测所有 COM 口与常见串口参数，识别设备后回填端口名；
    /// 波特率/停止位同时写入运行期驱动参数，无需重启即可生效。
    /// </summary>
    [RelayCommand]
    public async Task AutoDetectPortsAsync()
    {
        if (UseMockHardware)
        {
            AutoDetectSummary = Loc.T("MsgAutoDetectMock", "Auto detection is not needed in mock mode.");
            AutoDetectSummaryBrush = IdleBrush;
            return;
        }

        if (IsAutoDetecting) return;
        IsAutoDetecting = true;
        AutoDetectSummary = Loc.T("MsgAutoDetectRunning", "Probing serial ports (read-only)...");
        AutoDetectSummaryBrush = IdleBrush;

        try
        {
            IReadOnlyList<SerialProbeResult> hits;
            if (_hardware != null)
            {
                hits = await _hardware.AutoDetectAsync(EnableTempHumiSensor);
            }
            else
            {
                var preferred = new Dictionary<DeviceKind, SerialConnectionParams>
                {
                    [DeviceKind.Io] = SerialConnectionParams.FromSettings(DeviceKind.Io, Com4I4D),
                    [DeviceKind.Electric] = SerialConnectionParams.FromSettings(DeviceKind.Electric, Com871XC),
                    [DeviceKind.Pressure] = SerialConnectionParams.FromSettings(DeviceKind.Pressure, Com218A),
                    [DeviceKind.TempHumi] = SerialConnectionParams.FromSettings(DeviceKind.TempHumi, ComDwsp)
                };
                hits = await _detector.DetectAllAsync(preferred, EnableTempHumiSensor);
            }

            RefreshDetectedPorts();
            foreach (var hit in hits)
            {
                switch (hit.Device)
                {
                    case DeviceKind.Io: Com4I4D = hit.Parameters.PortName; break;
                    case DeviceKind.Electric: Com871XC = hit.Parameters.PortName; break;
                    case DeviceKind.Pressure: Com218A = hit.Parameters.PortName; break;
                    case DeviceKind.TempHumi: ComDwsp = hit.Parameters.PortName; break;
                }
            }
            RefreshPortDiagnostics();

            if (hits.Count == 0)
            {
                AutoDetectSummary = Loc.T("MsgAutoDetectNone", "No device responded. Check wiring and port drivers.");
                AutoDetectSummaryBrush = WarnBrush;
                SetStatusNotice(AutoDetectSummary, isError: true);
                return;
            }

            var details = string.Join(" | ", hits.Select(h => h.Describe()));
            AutoDetectSummary = Loc.F("MsgAutoDetectDone", "Detected {0} device(s): {1}", hits.Count, details);
            AutoDetectSummaryBrush = OkBrush;
            SetStatusNotice(AutoDetectSummary);
        }
        catch (Exception ex)
        {
            AutoDetectSummary = Loc.F("MsgAutoDetectFailed", "Auto detection failed: {0}", ex.Message);
            AutoDetectSummaryBrush = ErrorBrush;
            SetStatusNotice(AutoDetectSummary, isError: true);
        }
        finally
        {
            IsAutoDetecting = false;
        }
    }

    public void RefreshLocalizedText()
    {
        RefreshPortDiagnostics();
        RefreshOverviewMetadata();
    }

    private void RefreshOverviewMetadata()
    {
        CurrentModeText = UseMockHardware
            ? Loc.T("SysModeMockShort", "Mock")
            : Loc.T("SysModeRealShort", "Real bench");
        CurrentLanguageText = SelectedLanguage switch
        {
            "zh-CN" => Loc.T("LangChinese", "Chinese"),
            "de-DE" => Loc.T("LangGerman", "German"),
            _ => Loc.T("LangEnglish", "English")
        };
        CurrentThemeText = App.IsDarkTheme
            ? Loc.T("SysThemeDark", "Dark Console")
            : Loc.T("SysThemeLight", "Light");
        CurrentPrinterText = string.IsNullOrWhiteSpace(LabelPrinterName)
            ? Loc.T("SysPrinterAsk", "Ask on print")
            : LabelPrinterName.Trim();
    }

    private void RefreshPortDiagnostics()
    {
        RefreshOverviewMetadata();

        if (UseMockHardware)
        {
            var mockStatus = new PortStatus(Loc.T("PortStatusMock", "● simulated"), OkBrush);
            Com4I4DStatus = mockStatus;
            Com871XCStatus = mockStatus;
            Com218AStatus = mockStatus;
            ComDwspStatus = mockStatus;
            PortValidationMessage = Loc.T("MsgMockPortConfig", "Mock hardware is active — all four devices are simulated; no wiring or serial ports are required.");
            PortValidationBrush = OkBrush;
            HasPortValidationMessage = !string.IsNullOrWhiteSpace(PortValidationMessage);
            DetectedPortsSummary = Loc.T("MockConnectionSummary", "4 simulated devices online");
            PortOverviewState = "Mock";
            OverviewBadgeText = Loc.T("SysOverviewMockBadge", "Mock mode");
            ReadyDevicesFractionText = "4 / 4";
            ReadyDevicesRatio = 100;
            HasDevicesIssue = false;
            ConnectionSummary = Loc.T("MockConnectionSummary", "4 simulated devices online");
            ConnectionSummaryBrush = OkBrush;
            ConnectionErrorTip = string.Empty;
            return;
        }

        var checks = CheckPorts();
        Com4I4DStatus = StatusFor(checks[0]);
        Com871XCStatus = StatusFor(checks[1]);
        Com218AStatus = StatusFor(checks[2]);
        ComDwspStatus = StatusFor(checks[3]);

        var enabledChecks = checks.Where(c => c.State != "Disabled").ToList();
        int okCount = enabledChecks.Count(c => c.State == "Ok");
        int totalEnabled = enabledChecks.Count;
        int issueCount = enabledChecks.Count(c => c.State != "Ok");
        ReadyDevicesFractionText = $"{okCount} / {totalEnabled}";
        ReadyDevicesRatio = totalEnabled > 0 ? Math.Round(okCount * 100.0 / totalEnabled, 1) : 100;
        DetectedPortsSummary = Loc.F("SysDetectedPortsCount", "{0} available port(s) detected", _detectedPorts.Count);

        var bad = checks.FirstOrDefault(c => c.State is "Empty" or "Invalid" or "Duplicate");
        int missing = checks.Count(c => c.State == "Missing");
        if (bad != null)
        {
            PortValidationMessage = Loc.F("MsgPortConfigError", "✗ {0}: check serial port configuration", bad.Device);
            PortValidationBrush = ErrorBrush;
            PortOverviewState = "Error";
            OverviewBadgeText = Loc.F("SysOverviewIssueCount", "{0} issue(s)", issueCount);
            HasDevicesIssue = true;
        }
        else if (missing > 0)
        {
            PortValidationMessage = Loc.F("MsgPortConfigWarning", "{0} port(s) not detected — check wiring or refresh", missing);
            PortValidationBrush = WarnBrush;
            PortOverviewState = "Warning";
            OverviewBadgeText = Loc.F("SysOverviewIssueCount", "{0} issue(s)", issueCount);
            HasDevicesIssue = true;
        }
        else
        {
            PortValidationMessage = Loc.T("MsgPortConfigOk", "✓ Serial port configuration OK");
            PortValidationBrush = OkBrush;
            PortOverviewState = "Ok";
            OverviewBadgeText = Loc.T("SysOverviewAllReady", "All ready");
            HasDevicesIssue = false;
        }
        HasPortValidationMessage = !string.IsNullOrWhiteSpace(PortValidationMessage);

        if (_hardware == null)
        {
            ConnectionSummary = string.Empty;
            ConnectionErrorTip = string.Empty;
            ConnectionSummaryBrush = IdleBrush;
            return;
        }

        string Mark(bool connected, bool enabled = true) => !enabled
            ? Loc.T("PortDisabledMark", "— disabled")
            : connected ? Loc.T("PortOnlineMark", "● online") : Loc.T("PortOfflineMark", "○ offline");

        bool allOnline = _hardware.IO.IsConnected && _hardware.Pressure.IsConnected && _hardware.Electric.IsConnected
                         && (!EnableTempHumiSensor || _hardware.TempHumi.IsConnected);
        var parts = new[]
        {
            $"4I4D {Mark(_hardware.IO.IsConnected)}",
            $"218A {Mark(_hardware.Pressure.IsConnected)}",
            $"871XC {Mark(_hardware.Electric.IsConnected)}",
            $"BDSWL {Mark(_hardware.TempHumi.IsConnected, EnableTempHumiSensor)}"
        };
        string prefix = _hardware.UseMock ? Loc.T("MockStatusPrefix", "Mock: ") : string.Empty;
        ConnectionSummary = prefix + string.Join("   ", parts);
        ConnectionSummaryBrush = allOnline ? OkBrush : ErrorBrush;
        ConnectionErrorTip = _hardware.LastConnectionErrors.Count == 0
            ? Loc.T("MsgNoConnectionErrors", "No connection errors at last startup.")
            : string.Join("\n", _hardware.LastConnectionErrors);
    }

    private void SetStatusNotice(string message, bool isError = false)
    {
        StatusNotice = message;
        StatusNoticeBrush = isError ? ErrorBrush : OkBrush;
    }
}
