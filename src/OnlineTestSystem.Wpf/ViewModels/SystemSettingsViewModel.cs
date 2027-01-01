using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class SystemSettingsViewModel : ObservableObject, IThemeAware
{
    private enum StatusTone { Idle, Ok, Warn, Error }

    private StatusTone _statusNoticeTone = StatusTone.Idle;
    private StatusTone _autoDetectTone = StatusTone.Idle;
    private readonly OnlineTestRepository _repo;
    private readonly HardwareManager? _hardware;
    private readonly SerialDeviceDetector _detector;
    private readonly LabelPrintService? _labelPrinter;
    private readonly AuditLogger? _audit;
    private readonly ProfessionalReportService? _reportService;
    private readonly HashSet<string> _detectedPorts = new(StringComparer.OrdinalIgnoreCase);
    private bool _isLoading;

    public ObservableCollection<string> AvailablePorts { get; } = new();
    public ObservableCollection<string> AvailablePrinters { get; } = new();

    public sealed record PortStatus(string Text, Brush Brush);

    [ObservableProperty] private bool _useMockHardware;
    [ObservableProperty] private string _com4I4D = "COM1";
    [ObservableProperty] private string _comZWD415 = "COM2";
    [ObservableProperty] private string _com218A = "COM3";
    [ObservableProperty] private string _comDwsp = "COM4";
    [ObservableProperty] private string _comPowerSupply = "COM5";
    [ObservableProperty] private string _comAcPowerSource = "COM6";
    [ObservableProperty] private bool _enableTempHumiSensor;
    [ObservableProperty] private bool _enablePowerSupply = true;
    [ObservableProperty] private bool _enableAcPowerSource = true;
    /// <summary>待机产品接入检测自动开测全局开关（默认关闭；保存后由引擎按新配置立即生效）。</summary>
    [ObservableProperty] private bool _enableStandbyProductDetection;
    /// <summary>转速采集开关与串口（老程序 [RPM]/SDD4040；暂未在设置页显式展示，保存时原样保留）。</summary>
    public bool EnableRpmSensor { get; set; }
    public string ComRpm { get; set; } = string.Empty;

    // ── 全局电压设置（旧版 AirPerformanceTestSystem 口径）────────────────
    [ObservableProperty] private double _testVoltage = 220;
    [ObservableProperty] private double _voltageDifferenceLimitV = 5;
    [ObservableProperty] private double _dcVoltageCompensation = 0;
    [ObservableProperty] private int _dcVoltageDecimalPlaces = 3;

    /// <summary>环境处理策略下拉：0 = 严格，1 = 生产，2 = 工程；Mock 自动按模拟处理。</summary>
    [ObservableProperty] private int _environmentPolicyIndex = 1;

    // ── IO 卡通道映射（功能 → Y/X 通道号：输出 1..16，输入 1..8）──
    public IReadOnlyList<int> IoOutputChannelNumbers { get; } = Enumerable.Range(1, IoChannelMapping.OutputChannelCount).ToArray();
    public IReadOnlyList<int> IoInputChannelNumbers { get; } = Enumerable.Range(1, IoChannelMapping.InputChannelCount).ToArray();

    [ObservableProperty] private int _ioDcSupplyChannel = 1;
    [ObservableProperty] private int _ioAcSupplyChannel = 2;
    [ObservableProperty] private int _ioOpenCylinderChannel = 3;
    [ObservableProperty] private int _ioEtaCylinderChannel = 4;
    [ObservableProperty] private int _ioEtaCylinder2Channel = 9;
    [ObservableProperty] private int _ioEtaCylinder3Channel = 10;
    [ObservableProperty] private int _ioYellowLightChannel = 5;
    [ObservableProperty] private int _ioGreenLightChannel = 6;
    [ObservableProperty] private int _ioRedLightChannel = 7;
    [ObservableProperty] private int _ioBuzzerChannel = 8;
    [ObservableProperty] private int _ioEmergencyStopChannel = 1;
    [ObservableProperty] private int _ioLeftStartChannel = 2;
    [ObservableProperty] private int _ioRightStartChannel = 3;
    /// <summary>0 = Modbus RTU，1 = SCPI（对应界面下拉项顺序）。</summary>
    [ObservableProperty] private int _powerSupplyProtocolIndex;
    [ObservableProperty] private string _selectedLanguage = "zh-CN";
    [ObservableProperty] private string _labelPrinterName = string.Empty;
    [ObservableProperty] private bool _isResultSoundEnabled = App.IsResultSoundEnabled;

    // ── 专业报告抬头与追溯信息 ──────────────────────────────────────────
    [ObservableProperty] private string _reportCompanyName = string.Empty;
    [ObservableProperty] private string _reportCompanyAddress = string.Empty;
    [ObservableProperty] private string _reportCompanyContact = string.Empty;
    [ObservableProperty] private string _reportLogoPath = string.Empty;
    [ObservableProperty] private string _reportDeviceCode = string.Empty;
    [ObservableProperty] private string _reportStationCode = string.Empty;
    [ObservableProperty] private string _reportLineCode = string.Empty;
    [ObservableProperty] private string _reportIoModel = string.Empty;
    [ObservableProperty] private string _reportIoSerialNumber = string.Empty;
    [ObservableProperty] private string _reportPowerMeterModel = string.Empty;
    [ObservableProperty] private string _reportPowerMeterSerialNumber = string.Empty;
    [ObservableProperty] private string _reportPressureMeterModel = string.Empty;
    [ObservableProperty] private string _reportPressureMeterSerialNumber = string.Empty;
    [ObservableProperty] private string _reportTempHumiModel = string.Empty;
    [ObservableProperty] private string _reportTempHumiSerialNumber = string.Empty;
    [ObservableProperty] private string _reportStandardVersion = string.Empty;
    [ObservableProperty] private string _reportMethodNumber = string.Empty;
    [ObservableProperty] private string _reportNoPrefix = "RPT";

    partial void OnIsResultSoundEnabledChanged(bool value) => App.SetResultSoundEnabled(value);

    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private Brush _statusNoticeBrush = Brushes.Gray;
    [ObservableProperty] private PortStatus _com4I4DStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _comZWD415Status = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _com218AStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _comDwspStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _comPowerSupplyStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _comAcPowerSourceStatus = new(string.Empty, Brushes.Gray);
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
        SerialDeviceDetector? detector = null,
        ProfessionalReportService? reportService = null)
    {
        _repo = repo;
        _hardware = hardware;
        _detector = detector ?? hardware?.Detector ?? new SerialDeviceDetector();
        _labelPrinter = labelPrinter;
        _audit = audit;
        _reportService = reportService;

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Com4I4D) or nameof(ComZWD415) or nameof(Com218A)
                or nameof(ComDwsp) or nameof(ComPowerSupply) or nameof(ComAcPowerSource)
                or nameof(EnableTempHumiSensor) or nameof(EnablePowerSupply) or nameof(EnableAcPowerSource)
                or nameof(UseMockHardware))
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
                nameof(Com4I4DStatus) or nameof(ComZWD415Status) or nameof(Com218AStatus) or nameof(ComDwspStatus)
                or nameof(ComPowerSupplyStatus) or nameof(ComAcPowerSourceStatus) or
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
            ComZWD415 = runtime.ComZWD415;
            Com218A = runtime.Com218A;
            ComDwsp = runtime.ComDwsp;
            ComPowerSupply = runtime.ComPowerSupply;
            ComAcPowerSource = runtime.ComAcPowerSource;
            EnableTempHumiSensor = runtime.EnableTempHumiSensor;
            EnablePowerSupply = runtime.EnablePowerSupply;
            EnableAcPowerSource = runtime.EnableAcPowerSource;
            EnableStandbyProductDetection = runtime.EnableStandbyProductDetection;
            EnableRpmSensor = runtime.EnableRpmSensor;
            ComRpm = runtime.ComRpm ?? string.Empty;
            TestVoltage = runtime.TestVoltage;
            VoltageDifferenceLimitV = runtime.VoltageDifferenceLimitV;
            DcVoltageCompensation = runtime.DcVoltageCompensation;
            DcVoltageDecimalPlaces = runtime.DcVoltageDecimalPlaces;
            EnvironmentPolicyIndex = runtime.EnvironmentProcessingPolicy switch
            {
                EnvironmentPolicy.Strict => 0,
                EnvironmentPolicy.Engineering => 2,
                _ => 1
            };
            PowerSupplyProtocolIndex = runtime.PowerSupplyProtocol == PowerSupplyProtocol.Scpi ? 1 : 0;

            var ioMap = IoChannelMapping.FromJson(runtime.IoChannelMapJson);
            IoDcSupplyChannel = ioMap.DcSupply;
            IoAcSupplyChannel = ioMap.AcSupply;
            IoOpenCylinderChannel = ioMap.OpenCylinder;
            IoEtaCylinderChannel = ioMap.EtaCylinder;
            IoEtaCylinder2Channel = ioMap.EtaCylinder2;
            IoEtaCylinder3Channel = ioMap.EtaCylinder3;
            IoYellowLightChannel = ioMap.YellowLight;
            IoGreenLightChannel = ioMap.GreenLight;
            IoRedLightChannel = ioMap.RedLight;
            IoBuzzerChannel = ioMap.Buzzer;
            IoEmergencyStopChannel = ioMap.EmergencyStop;
            IoLeftStartChannel = ioMap.LeftStart;
            IoRightStartChannel = ioMap.RightStart;
            SelectedLanguage = runtime.Language;
            LabelPrinterName = runtime.LabelPrinterName ?? string.Empty;

            if (_reportService != null)
            {
                var profile = await _reportService.GetStationProfileAsync();
                ReportCompanyName = profile.CompanyName;
                ReportCompanyAddress = profile.CompanyAddress;
                ReportCompanyContact = profile.CompanyContact;
                ReportLogoPath = profile.LogoPath;
                ReportDeviceCode = profile.DeviceCode;
                ReportStationCode = profile.StationCode;
                ReportLineCode = profile.LineCode;
                ReportIoModel = profile.IoModel;
                ReportIoSerialNumber = profile.IoSerialNumber;
                ReportPowerMeterModel = profile.PowerMeterModel;
                ReportPowerMeterSerialNumber = profile.PowerMeterSerialNumber;
                ReportPressureMeterModel = profile.PressureMeterModel;
                ReportPressureMeterSerialNumber = profile.PressureMeterSerialNumber;
                ReportTempHumiModel = profile.TempHumiModel;
                ReportTempHumiSerialNumber = profile.TempHumiSerialNumber;
                ReportStandardVersion = profile.StandardVersion;
                ReportMethodNumber = profile.MethodNumber;
                ReportNoPrefix = profile.ReportNoPrefix;
            }

            RefreshDetectedPorts();
            RefreshPrinters();
            RefreshPortDiagnostics();
            var detected = _hardware?.LastAutoDetectSummary;
            if (!string.IsNullOrWhiteSpace(detected))
            {
                SetAutoDetectSummary(Loc.F("MsgRuntimeAutoDetected", "Effective auto-detected parameters: {0}", detected), StatusTone.Ok);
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
        if (!ValidateIoChannelMapping(out var ioError))
        {
            ShowValidationNotice(ioError);
            return false;
        }

        if (!ValidateVoltageSettings(out var voltageError))
        {
            ShowValidationNotice(voltageError);
            return false;
        }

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
            await SaveReportProfileAsync();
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

    /// <summary>报告抬头是独立表；与运行设置一起保存，避免用户点一次保存只生效一半。</summary>
    private async Task SaveReportProfileAsync()
    {
        if (_reportService == null) return;
        var profile = await _reportService.GetStationProfileAsync();
        profile.CompanyName = ReportCompanyName.Trim();
        profile.CompanyAddress = ReportCompanyAddress.Trim();
        profile.CompanyContact = ReportCompanyContact.Trim();
        profile.LogoPath = ReportLogoPath.Trim();
        profile.DeviceCode = ReportDeviceCode.Trim();
        profile.StationCode = ReportStationCode.Trim();
        profile.LineCode = ReportLineCode.Trim();
        profile.IoModel = ReportIoModel.Trim();
        profile.IoSerialNumber = ReportIoSerialNumber.Trim();
        profile.PowerMeterModel = ReportPowerMeterModel.Trim();
        profile.PowerMeterSerialNumber = ReportPowerMeterSerialNumber.Trim();
        profile.PressureMeterModel = ReportPressureMeterModel.Trim();
        profile.PressureMeterSerialNumber = ReportPressureMeterSerialNumber.Trim();
        profile.TempHumiModel = ReportTempHumiModel.Trim();
        profile.TempHumiSerialNumber = ReportTempHumiSerialNumber.Trim();
        profile.StandardVersion = ReportStandardVersion.Trim();
        profile.MethodNumber = ReportMethodNumber.Trim();
        profile.ReportNoPrefix = ReportNoPrefix.Trim();
        await _reportService.SaveStationProfileAsync(profile);
    }

    private IoChannelMapping BuildIoChannelMapping() => new()
    {
        DcSupply = IoDcSupplyChannel,
        AcSupply = IoAcSupplyChannel,
        OpenCylinder = IoOpenCylinderChannel,
        EtaCylinder = IoEtaCylinderChannel,
        EtaCylinder2 = IoEtaCylinder2Channel,
        EtaCylinder3 = IoEtaCylinder3Channel,
        YellowLight = IoYellowLightChannel,
        GreenLight = IoGreenLightChannel,
        RedLight = IoRedLightChannel,
        Buzzer = IoBuzzerChannel,
        EmergencyStop = IoEmergencyStopChannel,
        LeftStart = IoLeftStartChannel,
        RightStart = IoRightStartChannel
    };

    /// <summary>旧版全局电压口径校验：试验电压 > 0、阈值非负、直流补偿有限、小数位 0~6。</summary>
    public bool ValidateVoltageSettings(out string error)
    {
        if (!double.IsFinite(TestVoltage) || TestVoltage <= 0)
        {
            error = Loc.T("ValTestVoltage", "Test voltage must be greater than 0 V.");
            return false;
        }
        if (!double.IsFinite(VoltageDifferenceLimitV) || VoltageDifferenceLimitV < 0)
        {
            error = Loc.T("ValVoltageDifferenceLimit", "Voltage difference limit must not be negative.");
            return false;
        }
        if (!double.IsFinite(DcVoltageCompensation))
        {
            error = Loc.T("ValDcVoltageCompensation", "DC voltage compensation must be a valid number.");
            return false;
        }
        if (DcVoltageDecimalPlaces is < 0 or > 6)
        {
            error = Loc.T("ValDcVoltageDecimalPlaces", "DC decimal places must be between 0 and 6.");
            return false;
        }
        error = string.Empty;
        return true;
    }

    private bool ValidateIoChannelMapping(out string error)
    {
        var map = BuildIoChannelMapping();
        if (map.TryFindOutputConflict(out int y))
        {
            error = Loc.F("ValIoOutputDuplicate", "IO output channel Y{0} is assigned more than once.", y);
            return false;
        }
        if (map.TryFindInputConflict(out int x))
        {
            error = Loc.F("ValIoInputDuplicate", "IO input channel X{0} is assigned more than once.", x);
            return false;
        }
        error = string.Empty;
        return true;
    }

    private void ApplyFieldsTo(AppRuntimeSettings settings)
    {
        settings.UseMockHardware = UseMockHardware;
        settings.Com4I4D = Com4I4D.Trim();
        settings.ComZWD415 = ComZWD415.Trim();
        settings.Com218A = Com218A.Trim();
        settings.ComDwsp = ComDwsp.Trim();
        settings.ComPowerSupply = ComPowerSupply.Trim();
        settings.ComAcPowerSource = ComAcPowerSource.Trim();
        settings.EnableTempHumiSensor = EnableTempHumiSensor;
        settings.EnablePowerSupply = EnablePowerSupply;
        settings.EnableAcPowerSource = EnableAcPowerSource;
        settings.EnableStandbyProductDetection = EnableStandbyProductDetection;
        settings.EnableRpmSensor = EnableRpmSensor;
        settings.ComRpm = ComRpm?.Trim() ?? string.Empty;
        settings.TestVoltage = TestVoltage;
        settings.VoltageDifferenceLimitV = VoltageDifferenceLimitV;
        settings.DcVoltageCompensation = DcVoltageCompensation;
        settings.DcVoltageDecimalPlaces = DcVoltageDecimalPlaces;
        settings.EnvironmentProcessingPolicy = EnvironmentPolicyIndex switch
        {
            0 => EnvironmentPolicy.Strict,
            2 => EnvironmentPolicy.Engineering,
            _ => EnvironmentPolicy.Production
        };
        settings.PowerSupplyProtocol = CurrentPowerSupplyProtocol;
        settings.IoChannelMapJson = BuildIoChannelMapping().ToJson();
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

    private static Brush OkBrush => ThemeBrush.Get("Brush.PassText", 0xFF007A5A);
    private static Brush WarnBrush => ThemeBrush.Get("Brush.Warning", 0xFFB45309);
    private static Brush ErrorBrush => ThemeBrush.Get("Brush.FailText", 0xFFB54A00);
    private static Brush IdleBrush => ThemeBrush.Get("Brush.TextDisabled", 0xFF6B7280);

    private static Brush ToneBrush(StatusTone tone) => tone switch
    {
        StatusTone.Ok => OkBrush,
        StatusTone.Warn => WarnBrush,
        StatusTone.Error => ErrorBrush,
        _ => IdleBrush
    };

    private void SetAutoDetectSummary(string text, StatusTone tone)
    {
        AutoDetectSummary = text;
        _autoDetectTone = tone;
        AutoDetectSummaryBrush = ToneBrush(tone);
    }

    /// <summary>换肤后重新取色：状态画刷已缓存在 VM 里，DataContext 由主题刷新统一通知。</summary>
    public void OnThemeChanged()
    {
        RefreshPortDiagnostics();
        StatusNoticeBrush = ToneBrush(_statusNoticeTone);
        AutoDetectSummaryBrush = ToneBrush(_autoDetectTone);
    }

    private sealed record PortCheck(string Device, string Port, string State, string? Detail);

    private static bool IsValidPortName(string port) =>
        (port.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
         && int.TryParse(port[3..], out var n) && n > 0)
        || port.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsPort(IEnumerable<string> source, string port) =>
        source.Any(x => string.Equals(x, port, StringComparison.OrdinalIgnoreCase));

    private PowerSupplyProtocol CurrentPowerSupplyProtocol =>
        PowerSupplyProtocolIndex == 1 ? PowerSupplyProtocol.Scpi : PowerSupplyProtocol.ModbusRtu;

    private List<PortCheck> CheckPorts()
    {
        var result = new List<PortCheck>(6);
        var owners = new Dictionary<string, List<(string Device, DeviceKind Kind, SerialConnectionParams Params)>>(
            StringComparer.OrdinalIgnoreCase);
        var defs = new (string Device, DeviceKind Kind, string Value, bool Required)[]
        {
            ("4I4D", DeviceKind.Io, Com4I4D, true),
            ("ZWD415", DeviceKind.Electric, ComZWD415, true),
            ("218A", DeviceKind.Pressure, Com218A, true),
            ("BDSWL", DeviceKind.TempHumi, ComDwsp, EnableTempHumiSensor),
            ("PSU", DeviceKind.PowerSupply, ComPowerSupply, EnablePowerSupply),
            ("HEC-1110", DeviceKind.AcPowerSource, ComAcPowerSource, EnableAcPowerSource)
        };

        foreach (var (device, kind, value, required) in defs)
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

            SerialConnectionParams parameters = _hardware?.ResolveConnectionParams(
                kind, port, CurrentPowerSupplyProtocol)
                ?? SerialConnectionParams.FromSettings(kind, port, CurrentPowerSupplyProtocol);
            if (owners.TryGetValue(port, out var existing))
            {
                // 同一条 RS485 总线上线路参数一致、从站地址不同的 Modbus 从站允许共用端口
                // （如 4I4D + ZWD415 共用 COM2）；其余重复端口仍判为冲突。
                string? conflict = null;
                foreach (var owner in existing)
                {
                    if (!SerialPortSharing.CanShare(owner.Kind, owner.Params, kind, parameters))
                    {
                        conflict = owner.Device;
                        break;
                    }
                }
                if (conflict != null)
                {
                    result.Add(new PortCheck(device, port, "Duplicate", conflict));
                    continue;
                }
                existing.Add((device, kind, parameters));
            }
            else
            {
                owners[port] = new List<(string, DeviceKind, SerialConnectionParams)>
                {
                    (device, kind, parameters)
                };
            }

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

        var configured = new[] { Com4I4D, ComZWD415, Com218A, ComDwsp, ComPowerSupply, ComAcPowerSource }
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
            SetAutoDetectSummary(Loc.T("MsgAutoDetectMock", "Auto detection is not needed in mock mode."), StatusTone.Idle);
            return;
        }

        if (IsAutoDetecting) return;
        IsAutoDetecting = true;
        SetAutoDetectSummary(Loc.T("MsgAutoDetectRunning", "Probing serial ports (read-only)..."), StatusTone.Idle);

        try
        {
            IReadOnlyList<SerialProbeResult> hits;
            if (_hardware != null)
            {
                hits = await _hardware.AutoDetectAsync(EnableTempHumiSensor, EnablePowerSupply, EnableAcPowerSource);
            }
            else
            {
                var preferred = new Dictionary<DeviceKind, SerialConnectionParams>
                {
                    [DeviceKind.Io] = SerialConnectionParams.FromSettings(DeviceKind.Io, Com4I4D),
                    [DeviceKind.Electric] = SerialConnectionParams.FromSettings(DeviceKind.Electric, ComZWD415),
                    [DeviceKind.Pressure] = SerialConnectionParams.FromSettings(DeviceKind.Pressure, Com218A),
                    [DeviceKind.TempHumi] = SerialConnectionParams.FromSettings(DeviceKind.TempHumi, ComDwsp),
                    [DeviceKind.PowerSupply] = SerialConnectionParams.FromSettings(
                        DeviceKind.PowerSupply, ComPowerSupply, CurrentPowerSupplyProtocol),
                    [DeviceKind.AcPowerSource] = SerialConnectionParams.FromSettings(
                        DeviceKind.AcPowerSource, ComAcPowerSource)
                };
                hits = await _detector.DetectAllAsync(preferred, EnableTempHumiSensor, EnablePowerSupply, EnableAcPowerSource);
            }

            RefreshDetectedPorts();
            foreach (var hit in hits)
            {
                switch (hit.Device)
                {
                    case DeviceKind.Io: Com4I4D = hit.Parameters.PortName; break;
                    case DeviceKind.Electric: ComZWD415 = hit.Parameters.PortName; break;
                    case DeviceKind.Pressure: Com218A = hit.Parameters.PortName; break;
                    case DeviceKind.TempHumi: ComDwsp = hit.Parameters.PortName; break;
                    case DeviceKind.PowerSupply:
                        ComPowerSupply = hit.Parameters.PortName;
                        PowerSupplyProtocolIndex = hit.Parameters.Protocol == PowerSupplyProtocol.Scpi ? 1 : 0;
                        break;
                    case DeviceKind.AcPowerSource: ComAcPowerSource = hit.Parameters.PortName; break;
                }
            }
            RefreshPortDiagnostics();

            if (hits.Count == 0)
            {
                SetAutoDetectSummary(Loc.T("MsgAutoDetectNone", "No device responded. Check wiring and port drivers."), StatusTone.Warn);
                SetStatusNotice(AutoDetectSummary, isError: true);
                return;
            }

            var details = string.Join(" | ", hits.Select(h => h.Describe()));
            SetAutoDetectSummary(Loc.F("MsgAutoDetectDone", "Detected {0} device(s): {1}", hits.Count, details), StatusTone.Ok);
            SetStatusNotice(AutoDetectSummary);
        }
        catch (Exception ex)
        {
            SetAutoDetectSummary(Loc.F("MsgAutoDetectFailed", "Auto detection failed: {0}", ex.Message), StatusTone.Error);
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
            ComZWD415Status = mockStatus;
            Com218AStatus = mockStatus;
            ComDwspStatus = mockStatus;
            ComPowerSupplyStatus = mockStatus;
            ComAcPowerSourceStatus = mockStatus;
            PortValidationMessage = Loc.T("MsgMockPortConfig", "Mock hardware is active — all six devices are simulated; no wiring or serial ports are required.");
            PortValidationBrush = OkBrush;
            HasPortValidationMessage = !string.IsNullOrWhiteSpace(PortValidationMessage);
            DetectedPortsSummary = Loc.T("MockConnectionSummary", "6 simulated devices online");
            PortOverviewState = "Mock";
            OverviewBadgeText = Loc.T("SysOverviewMockBadge", "Mock mode");
            ReadyDevicesFractionText = "6 / 6";
            ReadyDevicesRatio = 100;
            HasDevicesIssue = false;
            ConnectionSummary = Loc.T("MockConnectionSummary", "6 simulated devices online");
            ConnectionSummaryBrush = OkBrush;
            ConnectionErrorTip = string.Empty;
            return;
        }

        var checks = CheckPorts();
        Com4I4DStatus = StatusFor(checks[0]);
        ComZWD415Status = StatusFor(checks[1]);
        Com218AStatus = StatusFor(checks[2]);
        ComDwspStatus = StatusFor(checks[3]);
        ComPowerSupplyStatus = StatusFor(checks[4]);
        ComAcPowerSourceStatus = StatusFor(checks[5]);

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
                         && (!EnableTempHumiSensor || _hardware.TempHumi.IsConnected)
                         && (!EnablePowerSupply || _hardware.PowerSupply.IsConnected)
                         && (!EnableAcPowerSource || _hardware.AcPowerSource.IsConnected);
        var parts = new[]
        {
            $"4I4D {Mark(_hardware.IO.IsConnected)}",
            $"218A {Mark(_hardware.Pressure.IsConnected)}",
            $"ZWD415 {Mark(_hardware.Electric.IsConnected)}",
            $"BDSWL {Mark(_hardware.TempHumi.IsConnected, EnableTempHumiSensor)}",
            $"PSU {Mark(_hardware.PowerSupply.IsConnected, EnablePowerSupply)}",
            $"HEC-1110 {Mark(_hardware.AcPowerSource.IsConnected, EnableAcPowerSource)}"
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
        _statusNoticeTone = isError ? StatusTone.Error : StatusTone.Ok;
        StatusNoticeBrush = ToneBrush(_statusNoticeTone);
    }
}
