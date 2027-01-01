using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    /// <summary>一条系统设置校验问题：文案 + 界面落点分区 + 可选绑定属性名（供界面聚焦具体控件）。</summary>
    public sealed record SystemSettingsValidationIssue(string Message, string SectionKey, string? Field = null);

    private static readonly string[] IoChannelPropertyNames =
    {
        nameof(IoDcSupplyChannel), nameof(IoAcSupplyChannel), nameof(IoOpenCylinderChannel),
        nameof(IoEtaCylinderChannel), nameof(IoEtaCylinder2Channel), nameof(IoEtaCylinder3Channel),
        nameof(IoYellowLightChannel), nameof(IoGreenLightChannel), nameof(IoRedLightChannel),
        nameof(IoBuzzerChannel), nameof(IoEmergencyStopChannel), nameof(IoLeftStartChannel),
        nameof(IoRightStartChannel)
    };

    private StatusTone _statusNoticeTone = StatusTone.Idle;
    private StatusTone _autoDetectTone = StatusTone.Idle;
    private StatusTone _portTestTone = StatusTone.Idle;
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

    // ── IO 通道映射的即时冲突提示（不依赖保存时才弹窗）────────────────────
    [ObservableProperty] private string _ioChannelConflictMessage = string.Empty;

    public bool HasIoChannelConflict => !string.IsNullOrWhiteSpace(IoChannelConflictMessage);

    partial void OnIoChannelConflictMessageChanged(string value) => OnPropertyChanged(nameof(HasIoChannelConflict));

    public bool IsIoDcSupplyConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoDcSupplyChannel);
    public bool IsIoAcSupplyConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoAcSupplyChannel);
    public bool IsIoOpenCylinderConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoOpenCylinderChannel);
    public bool IsIoEtaCylinderConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoEtaCylinderChannel);
    public bool IsIoEtaCylinder2Conflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoEtaCylinder2Channel);
    public bool IsIoEtaCylinder3Conflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoEtaCylinder3Channel);
    public bool IsIoYellowLightConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoYellowLightChannel);
    public bool IsIoGreenLightConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoGreenLightChannel);
    public bool IsIoRedLightConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoRedLightChannel);
    public bool IsIoBuzzerConflict => AppearsMoreThanOnce(OutputChannelAssignments(), IoBuzzerChannel);
    public bool IsIoEmergencyStopConflict => AppearsMoreThanOnce(InputChannelAssignments(), IoEmergencyStopChannel);
    public bool IsIoLeftStartConflict => AppearsMoreThanOnce(InputChannelAssignments(), IoLeftStartChannel);
    public bool IsIoRightStartConflict => AppearsMoreThanOnce(InputChannelAssignments(), IoRightStartChannel);

    private static readonly string[] IoConflictFlagPropertyNames =
    {
        nameof(IsIoDcSupplyConflict), nameof(IsIoAcSupplyConflict), nameof(IsIoOpenCylinderConflict),
        nameof(IsIoEtaCylinderConflict), nameof(IsIoEtaCylinder2Conflict), nameof(IsIoEtaCylinder3Conflict),
        nameof(IsIoYellowLightConflict), nameof(IsIoGreenLightConflict), nameof(IsIoRedLightConflict),
        nameof(IsIoBuzzerConflict), nameof(IsIoEmergencyStopConflict), nameof(IsIoLeftStartConflict),
        nameof(IsIoRightStartConflict)
    };

    private static bool AppearsMoreThanOnce((string Field, int Channel)[] assignments, int channel)
    {
        bool seen = false;
        foreach (var (_, value) in assignments)
        {
            if (value != channel) continue;
            if (seen) return true;
            seen = true;
        }
        return false;
    }

    private void RefreshIoConflictState()
    {
        IoChannelConflictMessage = FindIoChannelIssue()?.Message ?? string.Empty;
        foreach (var name in IoConflictFlagPropertyNames)
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void ResetIoChannelMapping()
    {
        var defaults = IoChannelMapping.Default;
        IoDcSupplyChannel = defaults.DcSupply;
        IoAcSupplyChannel = defaults.AcSupply;
        IoOpenCylinderChannel = defaults.OpenCylinder;
        IoEtaCylinderChannel = defaults.EtaCylinder;
        IoEtaCylinder2Channel = defaults.EtaCylinder2;
        IoEtaCylinder3Channel = defaults.EtaCylinder3;
        IoYellowLightChannel = defaults.YellowLight;
        IoGreenLightChannel = defaults.GreenLight;
        IoRedLightChannel = defaults.RedLight;
        IoBuzzerChannel = defaults.Buzzer;
        IoEmergencyStopChannel = defaults.EmergencyStop;
        IoLeftStartChannel = defaults.LeftStart;
        IoRightStartChannel = defaults.RightStart;
        RefreshIoConflictState();
    }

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

    // ── 报告 Logo 预览与校验（路径来自文本框或文件选择框）──────────────────
    [ObservableProperty] private ImageSource? _reportLogoPreview;
    [ObservableProperty] private string _reportLogoStatus = string.Empty;
    [ObservableProperty] private Brush _reportLogoStatusBrush = Brushes.Gray;

    public bool HasReportLogoPreview => ReportLogoPreview != null;
    public bool HasReportLogoStatus => !string.IsNullOrWhiteSpace(ReportLogoStatus);
    partial void OnReportLogoPreviewChanged(ImageSource? value) => OnPropertyChanged(nameof(HasReportLogoPreview));
    partial void OnReportLogoStatusChanged(string value) => OnPropertyChanged(nameof(HasReportLogoStatus));
    partial void OnReportLogoPathChanged(string value) => RefreshReportLogoPreview();

    [RelayCommand]
    private void ClearReportLogo() => ReportLogoPath = string.Empty;

    private void RefreshReportLogoPreview()
    {
        string path = (ReportLogoPath ?? string.Empty).Trim();
        ReportLogoPreview = null;
        if (path.Length == 0)
        {
            ReportLogoStatus = string.Empty;
            return;
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
        {
            ReportLogoStatus = Loc.T("ValReportLogoFormat", "仅支持 PNG/JPG/BMP 图片。");
            ReportLogoStatusBrush = ErrorBrush;
            return;
        }
        if (!File.Exists(path))
        {
            ReportLogoStatus = Loc.T("ValReportLogoMissing", "报告 Logo 文件不存在。");
            ReportLogoStatusBrush = ErrorBrush;
            return;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = 180;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            ReportLogoPreview = bitmap;
            ReportLogoStatus = Loc.F("MsgReportLogoOk", "已选择：{0}", Path.GetFileName(path));
            ReportLogoStatusBrush = OkBrush;
        }
        catch
        {
            ReportLogoStatus = Loc.T("ValReportLogoUnreadable", "无法读取该图片文件。");
            ReportLogoStatusBrush = ErrorBrush;
        }
    }

    // ── 自动探测回填后的每台设备识别摘要 ──────────────────────────────────
    [ObservableProperty] private string _ioDetectedInfo = string.Empty;
    [ObservableProperty] private string _electricDetectedInfo = string.Empty;
    [ObservableProperty] private string _pressureDetectedInfo = string.Empty;
    [ObservableProperty] private string _tempHumiDetectedInfo = string.Empty;
    [ObservableProperty] private string _powerSupplyDetectedInfo = string.Empty;
    [ObservableProperty] private string _acPowerSourceDetectedInfo = string.Empty;

    public bool HasIoDetectedInfo => !string.IsNullOrWhiteSpace(IoDetectedInfo);
    public bool HasElectricDetectedInfo => !string.IsNullOrWhiteSpace(ElectricDetectedInfo);
    public bool HasPressureDetectedInfo => !string.IsNullOrWhiteSpace(PressureDetectedInfo);
    public bool HasTempHumiDetectedInfo => !string.IsNullOrWhiteSpace(TempHumiDetectedInfo);
    public bool HasPowerSupplyDetectedInfo => !string.IsNullOrWhiteSpace(PowerSupplyDetectedInfo);
    public bool HasAcPowerSourceDetectedInfo => !string.IsNullOrWhiteSpace(AcPowerSourceDetectedInfo);
    partial void OnIoDetectedInfoChanged(string value) => OnPropertyChanged(nameof(HasIoDetectedInfo));
    partial void OnElectricDetectedInfoChanged(string value) => OnPropertyChanged(nameof(HasElectricDetectedInfo));
    partial void OnPressureDetectedInfoChanged(string value) => OnPropertyChanged(nameof(HasPressureDetectedInfo));
    partial void OnTempHumiDetectedInfoChanged(string value) => OnPropertyChanged(nameof(HasTempHumiDetectedInfo));
    partial void OnPowerSupplyDetectedInfoChanged(string value) => OnPropertyChanged(nameof(HasPowerSupplyDetectedInfo));
    partial void OnAcPowerSourceDetectedInfoChanged(string value) => OnPropertyChanged(nameof(HasAcPowerSourceDetectedInfo));

    private void ClearDetectedDeviceInfo()
    {
        IoDetectedInfo = string.Empty;
        ElectricDetectedInfo = string.Empty;
        PressureDetectedInfo = string.Empty;
        TempHumiDetectedInfo = string.Empty;
        PowerSupplyDetectedInfo = string.Empty;
        AcPowerSourceDetectedInfo = string.Empty;
    }

    // ── 串口连通测试（只读打开后立即关闭，不切换输出/仪表状态）──────────
    [ObservableProperty] private bool _isTestingPorts;
    [ObservableProperty] private string _portTestSummary = string.Empty;
    [ObservableProperty] private Brush _portTestSummaryBrush = Brushes.Gray;
    [ObservableProperty] private string _lastPortScanText = string.Empty;

    public bool HasPortTestSummary => !string.IsNullOrWhiteSpace(PortTestSummary);
    partial void OnPortTestSummaryChanged(string value) => OnPropertyChanged(nameof(HasPortTestSummary));
    partial void OnIsTestingPortsChanged(bool value) => NotifyPortBusyStateChanged();
    partial void OnIsAutoDetectingChanged(bool value) => NotifyPortBusyStateChanged();
    partial void OnUseMockHardwareChanged(bool value) => NotifyPortBusyStateChanged();
    partial void OnEnableTempHumiSensorChanged(bool value) => OnPropertyChanged(nameof(CanEditTempHumiPort));
    partial void OnEnablePowerSupplyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditPowerSupplyPort));
        OnPropertyChanged(nameof(CanEditPowerSupplyProtocol));
    }
    partial void OnEnableAcPowerSourceChanged(bool value) => OnPropertyChanged(nameof(CanEditAcPowerSourcePort));

    public bool IsPortBusy => IsAutoDetecting || IsTestingPorts;
    public bool CanEditPorts => !IsPortBusy;
    public bool CanAutoDetectPorts => !UseMockHardware && !IsPortBusy;
    public bool CanRefreshPorts => !UseMockHardware && !IsPortBusy;
    public bool CanTestPorts => !UseMockHardware && !IsPortBusy;
    public bool CanEditTempHumiPort => EnableTempHumiSensor && CanEditPorts;
    public bool CanEditPowerSupplyPort => EnablePowerSupply && CanEditPorts;
    public bool CanEditAcPowerSourcePort => EnableAcPowerSource && CanEditPorts;
    public bool CanEditPowerSupplyProtocol => EnablePowerSupply && CanEditPorts;
    public bool CanSaveSettings => IsDirty && !IsPortBusy;
    public bool CanDiscardSettings => IsDirty && !IsPortBusy;

    private void NotifyPortBusyStateChanged()
    {
        OnPropertyChanged(nameof(IsPortBusy));
        OnPropertyChanged(nameof(CanEditPorts));
        OnPropertyChanged(nameof(CanAutoDetectPorts));
        OnPropertyChanged(nameof(CanRefreshPorts));
        OnPropertyChanged(nameof(CanTestPorts));
        OnPropertyChanged(nameof(CanEditTempHumiPort));
        OnPropertyChanged(nameof(CanEditPowerSupplyPort));
        OnPropertyChanged(nameof(CanEditAcPowerSourcePort));
        OnPropertyChanged(nameof(CanEditPowerSupplyProtocol));
        OnPropertyChanged(nameof(CanSaveSettings));
        OnPropertyChanged(nameof(CanDiscardSettings));
    }

    private void SetPortTestSummary(string text, StatusTone tone)
    {
        PortTestSummary = text;
        _portTestTone = tone;
        PortTestSummaryBrush = ToneBrush(tone);
    }

    private void ClearPortTestSummary()
    {
        if (PortTestSummary.Length > 0) PortTestSummary = string.Empty;
    }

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
    [ObservableProperty] private string _connectionErrorTip = string.Empty;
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

    /// <summary>配置包导入/导出要求先把当前修改保存或放弃，避免导入后被静默覆盖、导出到旧值。</summary>
    public bool CanEditConfigPackage => !IsDirty;

    /// <summary>最近一次保存校验失败的问题（含分区与字段），成功后清空。</summary>
    public SystemSettingsValidationIssue? LastValidationIssue { get; private set; }

    /// <summary>用户可编辑字段的快照：IsDirty 由当前值与已保存快照比较得出，改回原值后自动恢复干净。</summary>
    private sealed record SettingsSnapshot(
        bool UseMockHardware,
        string Com4I4D, string ComZWD415, string Com218A, string ComDwsp, string ComPowerSupply, string ComAcPowerSource,
        bool EnableTempHumiSensor, bool EnablePowerSupply, bool EnableAcPowerSource,
        bool EnableStandbyProductDetection, bool EnableRpmSensor, string ComRpm,
        double TestVoltage, double VoltageDifferenceLimitV, double DcVoltageCompensation, int DcVoltageDecimalPlaces,
        int EnvironmentPolicyIndex, int PowerSupplyProtocolIndex,
        int IoDcSupplyChannel, int IoAcSupplyChannel, int IoOpenCylinderChannel, int IoEtaCylinderChannel,
        int IoEtaCylinder2Channel, int IoEtaCylinder3Channel, int IoYellowLightChannel, int IoGreenLightChannel,
        int IoRedLightChannel, int IoBuzzerChannel, int IoEmergencyStopChannel, int IoLeftStartChannel, int IoRightStartChannel,
        string SelectedLanguage, string LabelPrinterName,
        string ReportCompanyName, string ReportCompanyAddress, string ReportCompanyContact, string ReportLogoPath,
        string ReportDeviceCode, string ReportStationCode, string ReportLineCode,
        string ReportIoModel, string ReportIoSerialNumber,
        string ReportPowerMeterModel, string ReportPowerMeterSerialNumber,
        string ReportPressureMeterModel, string ReportPressureMeterSerialNumber,
        string ReportTempHumiModel, string ReportTempHumiSerialNumber,
        string ReportStandardVersion, string ReportMethodNumber, string ReportNoPrefix);

    private SettingsSnapshot? _savedSnapshot;

    private SettingsSnapshot CaptureSnapshot() => new(
        UseMockHardware,
        Com4I4D, ComZWD415, Com218A, ComDwsp, ComPowerSupply, ComAcPowerSource,
        EnableTempHumiSensor, EnablePowerSupply, EnableAcPowerSource,
        EnableStandbyProductDetection, EnableRpmSensor, ComRpm,
        TestVoltage, VoltageDifferenceLimitV, DcVoltageCompensation, DcVoltageDecimalPlaces,
        EnvironmentPolicyIndex, PowerSupplyProtocolIndex,
        IoDcSupplyChannel, IoAcSupplyChannel, IoOpenCylinderChannel, IoEtaCylinderChannel,
        IoEtaCylinder2Channel, IoEtaCylinder3Channel, IoYellowLightChannel, IoGreenLightChannel,
        IoRedLightChannel, IoBuzzerChannel, IoEmergencyStopChannel, IoLeftStartChannel, IoRightStartChannel,
        SelectedLanguage, LabelPrinterName,
        ReportCompanyName, ReportCompanyAddress, ReportCompanyContact, ReportLogoPath,
        ReportDeviceCode, ReportStationCode, ReportLineCode,
        ReportIoModel, ReportIoSerialNumber,
        ReportPowerMeterModel, ReportPowerMeterSerialNumber,
        ReportPressureMeterModel, ReportPressureMeterSerialNumber,
        ReportTempHumiModel, ReportTempHumiSerialNumber,
        ReportStandardVersion, ReportMethodNumber, ReportNoPrefix);

    /// <summary>右栏“待确认的高风险变更”提示：随编辑实时对比已保存快照，无需等点保存才发现。</summary>
    [ObservableProperty] private string _pendingHighRiskText = string.Empty;

    public bool HasPendingHighRiskChanges => !string.IsNullOrWhiteSpace(PendingHighRiskText);
    partial void OnPendingHighRiskTextChanged(string value) => OnPropertyChanged(nameof(HasPendingHighRiskChanges));

    private void RefreshPendingHighRiskState()
    {
        if (_savedSnapshot == null)
        {
            if (PendingHighRiskText.Length > 0) PendingHighRiskText = string.Empty;
            return;
        }
        var changes = DescribeHighRiskChanges(
            _savedSnapshot.UseMockHardware, _savedSnapshot.TestVoltage, _savedSnapshot.EnableStandbyProductDetection);
        PendingHighRiskText = string.Join("\n", changes.Select(change => "· " + change));
    }

    private List<string> DescribeHighRiskChanges(bool savedMock, double savedTestVoltage, bool savedStandby)
    {
        var changes = new List<string>();
        if (savedMock != UseMockHardware)
        {
            changes.Add(UseMockHardware
                ? Loc.T("MsgHighRiskMockOn", "切换到 Mock 模拟运行：不访问物理串口，测试结果不保存。")
                : Loc.T("MsgHighRiskMockOff", "关闭 Mock 切换到实机运行：返回测试台后按实机重新连接设备。"));
        }
        if (Math.Abs(savedTestVoltage - TestVoltage) > 1e-9)
        {
            changes.Add(Loc.F("MsgHighRiskTestVoltage", "全局试验电压：{0:0.###} V → {1:0.###} V", savedTestVoltage, TestVoltage));
        }
        if (savedStandby != EnableStandbyProductDetection)
        {
            changes.Add(EnableStandbyProductDetection
                ? Loc.T("MsgHighRiskStandbyOn", "开启待机产品接入检测自动开测：待机将闭合供电继电器并保持程控电源输出，检测到产品接入后自动开测。")
                : Loc.T("MsgHighRiskStandbyOff", "关闭待机产品接入检测自动开测：待机将断开供电继电器输出。"));
        }
        return changes;
    }

    private void RefreshDirtyState()
    {
        if (_isLoading || _savedSnapshot == null) return;
        SetDirty(!CaptureSnapshot().Equals(_savedSnapshot));
        RefreshPendingHighRiskState();
    }

    private void SetDirty(bool dirty)
    {
        if (IsDirty == dirty) return;
        IsDirty = dirty;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanEditConfigPackage));
        OnPropertyChanged(nameof(CanSaveSettings));
        OnPropertyChanged(nameof(CanDiscardSettings));
    }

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
                or nameof(UseMockHardware) or nameof(PowerSupplyProtocolIndex))
            {
                ClearPortTestSummary();
                RefreshPortDiagnostics();
            }
            else if (e.PropertyName is nameof(SelectedLanguage) or nameof(LabelPrinterName))
            {
                RefreshOverviewMetadata();
            }

            if (e.PropertyName != null && Array.IndexOf(IoChannelPropertyNames, e.PropertyName) >= 0)
            {
                RefreshIoConflictState();
            }

            if (e.PropertyName is nameof(EnvironmentPolicyIndex) or nameof(UseMockHardware))
                OnPropertyChanged(nameof(EnvironmentPolicySummary));

            RefreshDirtyState();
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
            RefreshIoConflictState();
            RefreshReportLogoPreview();
            ClearPortTestSummary();
            ClearDetectedDeviceInfo();
            LastValidationIssue = null;
            var detected = _hardware?.LastAutoDetectSummary;
            if (!string.IsNullOrWhiteSpace(detected))
            {
                SetAutoDetectSummary(Loc.F("MsgRuntimeAutoDetected", "Effective auto-detected parameters: {0}", detected), StatusTone.Ok);
            }
            _savedSnapshot = CaptureSnapshot();
            SetDirty(false);
            RefreshPendingHighRiskState();
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>
    /// 页面每次进入时调用：没有未保存修改就重新读取数据库（含端口扫描），
    /// 有未保存修改时保留表单，只静默重扫当前系统串口。
    /// </summary>
    public async Task RefreshOnActivatedAsync()
    {
        if (IsDirty)
        {
            RefreshPortScanSilently();
            return;
        }
        await LoadAsync();
    }

    /// <summary>不重载设置，只重扫系统串口并刷新诊断；窗口重新激活时调用，不影响未保存修改。</summary>
    public void RefreshPortScanSilently()
    {
        if (IsPortBusy) return;
        RefreshDetectedPorts();
        RefreshPortDiagnostics();
    }

    public async Task DiscardChangesAsync() => await LoadAsync();

    /// <summary>
    /// 全量校验：返回第一条阻断保存的问题（含分区与字段），编辑页保存与离开/关闭拦截共用同一入口，
    /// 保证任何入口失败时都能把用户送回出错设置项。
    /// </summary>
    public SystemSettingsValidationIssue? ValidateAll()
        => FindIoChannelIssue() ?? FindVoltageIssue() ?? FindReportLogoIssue() ?? FindPortIssue();

    private SystemSettingsValidationIssue? FindReportLogoIssue()
    {
        string path = (ReportLogoPath ?? string.Empty).Trim();
        if (path.Length == 0) return null;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
        {
            return new SystemSettingsValidationIssue(
                Loc.T("ValReportLogoFormat", "仅支持 PNG/JPG/BMP 图片。"),
                SectionKeys.SystemReport, nameof(ReportLogoPath));
        }
        if (!File.Exists(path))
        {
            return new SystemSettingsValidationIssue(
                Loc.T("ValReportLogoMissing", "报告 Logo 文件不存在。"),
                SectionKeys.SystemReport, nameof(ReportLogoPath));
        }
        return null;
    }

    private SystemSettingsValidationIssue? FindPortIssue()
    {
        if (UseMockHardware) return null;

        var bad = CheckPorts().FirstOrDefault(c => c.State is "Empty" or "Invalid" or "Duplicate");
        if (bad == null) return null;

        string message = bad.State switch
        {
            "Empty" => Loc.F("ValPortEmpty", "{0}: serial port is not configured.", bad.Device),
            "Invalid" => Loc.F("ValPortInvalid", "{0}: invalid port name '{1}'.", bad.Device, bad.Port),
            _ => Loc.F("ValPortDuplicate", "{0}: port '{1}' is already used by {2}.", bad.Device, bad.Port, bad.Detail ?? string.Empty)
        };
        return new SystemSettingsValidationIssue(message, SectionKeys.SystemPorts, PortFieldForDevice(bad.Device));
    }

    private static string? PortFieldForDevice(string device) => device switch
    {
        "4I4D" => nameof(Com4I4D),
        "ZWD415" => nameof(ComZWD415),
        "218A" => nameof(Com218A),
        "BDSWL" => nameof(ComDwsp),
        "PSU" => nameof(ComPowerSupply),
        "HEC-1110" => nameof(ComAcPowerSource),
        _ => null
    };

    public bool ValidatePortSettings(out string error)
    {
        var issue = FindPortIssue();
        error = issue?.Message ?? string.Empty;
        return issue == null;
    }

    /// <summary>
    /// 保存前的高风险差异摘要（Mock 切换、全局试验电压、待机自动开测）。
    /// 页面保存与离开/关闭时的保存共用，由界面弹确认框；无差异返回空列表。
    /// </summary>
    public async Task<IReadOnlyList<string>> GetHighRiskChangesAsync()
    {
        var saved = await _repo.GetRuntimeSettingsAsync();
        return DescribeHighRiskChanges(saved.UseMockHardware, saved.TestVoltage, saved.EnableStandbyProductDetection);
    }

    [RelayCommand]
    public async Task<bool> SaveAsync()
    {
        if (_savedSnapshot != null && !IsDirty)
        {
            LastValidationIssue = null;
            SetStatusNotice(Loc.T("MsgNoSettingsChanges", "没有需要保存的修改。"));
            return true;
        }

        var issue = ValidateAll();
        if (issue != null)
        {
            LastValidationIssue = issue;
            ShowValidationNotice(issue.Message);
            return false;
        }
        LastValidationIssue = null;

        var before = await _repo.GetRuntimeSettingsAsync();
        var current = await _repo.GetRuntimeSettingsAsync();
        ApplyFieldsTo(current);
        var audit = _audit?.Create(AuditActions.SaveRuntimeSettings, "runtime_settings", before, current);

        try
        {
            // 运行设置与报告站配置同事务提交：任一步失败整体回滚，避免"提示保存失败但一半已写入"。
            ReportStationProfile? profile = null;
            if (_reportService != null)
            {
                profile = await _reportService.GetStationProfileAsync();
                ApplyReportFieldsTo(profile);
            }
            await _repo.SaveRuntimeSettingsAndStationProfileWithAuditAsync(current, profile, audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save system settings failed");
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
            return false;
        }

        _savedSnapshot = CaptureSnapshot();
        SetDirty(false);
        RefreshPendingHighRiskState();
        SetStatusNotice(Loc.T("MsgSystemSettingsSaved", "System settings saved."));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    public void ShowValidationNotice(string message) => SetStatusNotice(message, isError: true);

    private void ApplyReportFieldsTo(ReportStationProfile profile)
    {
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
        var issue = FindVoltageIssue();
        error = issue?.Message ?? string.Empty;
        return issue == null;
    }

    private SystemSettingsValidationIssue? FindVoltageIssue()
    {
        if (!double.IsFinite(TestVoltage) || TestVoltage <= 0)
        {
            return new SystemSettingsValidationIssue(
                Loc.T("ValTestVoltage", "Test voltage must be greater than 0 V."),
                SectionKeys.SystemVoltage, nameof(TestVoltage));
        }
        if (!double.IsFinite(VoltageDifferenceLimitV) || VoltageDifferenceLimitV < 0)
        {
            return new SystemSettingsValidationIssue(
                Loc.T("ValVoltageDifferenceLimit", "Voltage difference limit must not be negative."),
                SectionKeys.SystemVoltage, nameof(VoltageDifferenceLimitV));
        }
        if (!double.IsFinite(DcVoltageCompensation))
        {
            return new SystemSettingsValidationIssue(
                Loc.T("ValDcVoltageCompensation", "DC voltage compensation must be a valid number."),
                SectionKeys.SystemVoltage, nameof(DcVoltageCompensation));
        }
        if (DcVoltageDecimalPlaces is < 0 or > 6)
        {
            return new SystemSettingsValidationIssue(
                Loc.T("ValDcVoltageDecimalPlaces", "DC decimal places must be between 0 and 6."),
                SectionKeys.SystemVoltage, nameof(DcVoltageDecimalPlaces));
        }
        return null;
    }

    public bool ValidateIoChannelMapping(out string error)
    {
        var issue = FindIoChannelIssue();
        error = issue?.Message ?? string.Empty;
        return issue == null;
    }

    private SystemSettingsValidationIssue? FindIoChannelIssue()
    {
        var map = BuildIoChannelMapping();
        if (map.TryFindOutputConflict(out int y))
        {
            return new SystemSettingsValidationIssue(
                Loc.F("ValIoOutputDuplicate", "IO output channel Y{0} is assigned more than once.", y),
                SectionKeys.SystemIoMap, FindDuplicateField(OutputChannelAssignments(), y));
        }
        if (map.TryFindInputConflict(out int x))
        {
            return new SystemSettingsValidationIssue(
                Loc.F("ValIoInputDuplicate", "IO input channel X{0} is assigned more than once.", x),
                SectionKeys.SystemIoMap, FindDuplicateField(InputChannelAssignments(), x));
        }
        return null;
    }

    private (string Field, int Channel)[] OutputChannelAssignments() => new[]
    {
        (nameof(IoDcSupplyChannel), IoDcSupplyChannel),
        (nameof(IoAcSupplyChannel), IoAcSupplyChannel),
        (nameof(IoOpenCylinderChannel), IoOpenCylinderChannel),
        (nameof(IoEtaCylinderChannel), IoEtaCylinderChannel),
        (nameof(IoEtaCylinder2Channel), IoEtaCylinder2Channel),
        (nameof(IoEtaCylinder3Channel), IoEtaCylinder3Channel),
        (nameof(IoYellowLightChannel), IoYellowLightChannel),
        (nameof(IoGreenLightChannel), IoGreenLightChannel),
        (nameof(IoRedLightChannel), IoRedLightChannel),
        (nameof(IoBuzzerChannel), IoBuzzerChannel)
    };

    private (string Field, int Channel)[] InputChannelAssignments() => new[]
    {
        (nameof(IoEmergencyStopChannel), IoEmergencyStopChannel),
        (nameof(IoLeftStartChannel), IoLeftStartChannel),
        (nameof(IoRightStartChannel), IoRightStartChannel)
    };

    /// <summary>重复分配时返回后出现的那个字段，界面聚焦到它即可直接改掉冲突。</summary>
    private static string? FindDuplicateField((string Field, int Channel)[] assignments, int channel)
    {
        bool seen = false;
        foreach (var (field, value) in assignments)
        {
            if (value != channel) continue;
            if (seen) return field;
            seen = true;
        }
        return null;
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
        PortTestSummaryBrush = ToneBrush(_portTestTone);
        RefreshReportLogoPreview();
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

        LastPortScanText = Loc.F("SysLastPortScan", "最近检测：{0:HH:mm:ss}", DateTime.Now);
        return succeeded;
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        if (IsPortBusy) return;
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

        if (IsPortBusy) return;
        IsAutoDetecting = true;
        ClearPortTestSummary();
        ClearDetectedDeviceInfo();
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
                    case DeviceKind.Io:
                        Com4I4D = hit.Parameters.PortName;
                        IoDetectedInfo = hit.Describe();
                        break;
                    case DeviceKind.Electric:
                        ComZWD415 = hit.Parameters.PortName;
                        ElectricDetectedInfo = hit.Describe();
                        break;
                    case DeviceKind.Pressure:
                        Com218A = hit.Parameters.PortName;
                        PressureDetectedInfo = hit.Describe();
                        break;
                    case DeviceKind.TempHumi:
                        ComDwsp = hit.Parameters.PortName;
                        TempHumiDetectedInfo = hit.Describe();
                        break;
                    case DeviceKind.PowerSupply:
                        ComPowerSupply = hit.Parameters.PortName;
                        PowerSupplyProtocolIndex = hit.Parameters.Protocol == PowerSupplyProtocol.Scpi ? 1 : 0;
                        PowerSupplyDetectedInfo = hit.Describe();
                        break;
                    case DeviceKind.AcPowerSource:
                        ComAcPowerSource = hit.Parameters.PortName;
                        AcPowerSourceDetectedInfo = hit.Describe();
                        break;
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

    /// <summary>
    /// 只读测试已配置串口的连通性：逐一打开后立即关闭，不发送任何切换输出/单位指令。
    /// 自动探测负责识别设备身份，这里只回答"串口能否打开、是否被占用"。
    /// </summary>
    [RelayCommand]
    public async Task TestPortsAsync()
    {
        if (UseMockHardware)
        {
            SetPortTestSummary(Loc.T("MsgAutoDetectMock", "Auto detection is not needed in mock mode."), StatusTone.Idle);
            return;
        }
        if (IsPortBusy) return;

        if (!ValidatePortSettings(out var validationError))
        {
            SetPortTestSummary(validationError, StatusTone.Error);
            SetStatusNotice(validationError, isError: true);
            return;
        }

        IsTestingPorts = true;
        SetPortTestSummary(Loc.T("MsgPortTestRunning", "正在测试串口连通（只读）…"), StatusTone.Idle);
        try
        {
            RefreshDetectedPorts();
            var defs = new (string Device, DeviceKind Kind, string Port, bool Enabled)[]
            {
                ("4I4D", DeviceKind.Io, Com4I4D.Trim(), true),
                ("ZWD415", DeviceKind.Electric, ComZWD415.Trim(), true),
                ("218A", DeviceKind.Pressure, Com218A.Trim(), true),
                ("BDSWL", DeviceKind.TempHumi, ComDwsp.Trim(), EnableTempHumiSensor),
                ("PSU", DeviceKind.PowerSupply, ComPowerSupply.Trim(), EnablePowerSupply),
                ("HEC-1110", DeviceKind.AcPowerSource, ComAcPowerSource.Trim(), EnableAcPowerSource)
            };

            int ok = 0;
            int total = 0;
            var parts = new List<string>();
            foreach (var (device, kind, port, enabled) in defs)
            {
                if (!enabled) continue;
                total++;
                SerialConnectionParams parameters = _hardware?.ResolveConnectionParams(kind, port, CurrentPowerSupplyProtocol)
                    ?? SerialConnectionParams.FromSettings(kind, port, CurrentPowerSupplyProtocol);
                try
                {
                    await using var channel = new SerialPortChannel();
                    await channel.OpenAsync(parameters.PortName, parameters.BaudRate, parameters.Parity,
                        parameters.DataBits, parameters.StopBits);
                    await channel.CloseAsync();
                    ok++;
                    parts.Add($"{device} {port} ✓");
                }
                catch (Exception ex)
                {
                    string reason = ex.Message.Length > 80 ? ex.Message[..80] : ex.Message;
                    parts.Add($"{device} {port} ✗ {reason}");
                }
            }

            bool allOk = ok == total;
            string summary = Loc.F("MsgPortTestDone", "串口连通测试：{0}/{1} 通过 — {2}", ok, total, string.Join("；", parts));
            SetPortTestSummary(summary, allOk ? StatusTone.Ok : StatusTone.Error);
            SetStatusNotice(summary, isError: !allOk);
        }
        catch (Exception ex)
        {
            SetPortTestSummary(Loc.F("MsgPortTestFailed", "串口连通测试失败：{0}", ex.Message), StatusTone.Error);
            SetStatusNotice(PortTestSummary, isError: true);
        }
        finally
        {
            IsTestingPorts = false;
            RefreshPortDiagnostics();
        }
    }

    public void RefreshLocalizedText()
    {
        RefreshPortDiagnostics();
        RefreshOverviewMetadata();
        RefreshIoConflictState();
        RefreshReportLogoPreview();
        OnPropertyChanged(nameof(EnvironmentPolicySummary));
        RefreshPendingHighRiskState();
    }

    /// <summary>主题按钮显示的是“切换到哪一边”，配合太阳/月亮图标，避免固定写“切换主题”。</summary>
    public string ThemeToggleText => App.IsDarkTheme
        ? Loc.T("BtnSwitchToLight", "切换到浅色")
        : Loc.T("BtnSwitchToDark", "切换到深色");

    public Geometry? ThemeToggleIcon => (App.IsDarkTheme
        ? Application.Current?.TryFindResource("Icon.Sun")
        : Application.Current?.TryFindResource("Icon.Moon")) as Geometry;

    /// <summary>环境处理策略下方按当前选项动态说明后果；Mock 下明确提示按模拟处理。</summary>
    public string EnvironmentPolicySummary => UseMockHardware
        ? Loc.T("EnvPolicySummaryMock", "当前为 Mock 仿真：环境数据按模拟处理，不进入正式质量统计。")
        : EnvironmentPolicyIndex switch
        {
            0 => Loc.T("EnvPolicySummaryStrict", "严格模式：环境数据无效时禁止开始正式测试，直到温湿度气压恢复有效。"),
            2 => Loc.T("EnvPolicySummaryEngineering", "工程模式：环境无效时使用默认值继续，但记录与报告会明确标记。"),
            _ => Loc.T("EnvPolicySummaryProduction", "生产模式：按当前配方对环境数据的要求决定，配方要求有效环境时无效即禁止测试。")
        };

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
        OnPropertyChanged(nameof(ThemeToggleText));
        OnPropertyChanged(nameof(ThemeToggleIcon));
    }

    private void RefreshPortDiagnostics()
    {
        RefreshOverviewMetadata();

        if (UseMockHardware)
        {
            var mockStatus = new PortStatus(Loc.T("PortStatusMock", "● simulated"), OkBrush);
            var disabledStatus = new PortStatus(Loc.T("PortStatusDisabled", "— disabled"), IdleBrush);
            Com4I4DStatus = mockStatus;
            ComZWD415Status = mockStatus;
            Com218AStatus = mockStatus;
            ComDwspStatus = EnableTempHumiSensor ? mockStatus : disabledStatus;
            ComPowerSupplyStatus = EnablePowerSupply ? mockStatus : disabledStatus;
            ComAcPowerSourceStatus = EnableAcPowerSource ? mockStatus : disabledStatus;
            PortValidationMessage = Loc.T("MsgMockPortConfig", "Mock hardware is active — all six devices are simulated; no wiring or serial ports are required.");
            PortValidationBrush = OkBrush;
            HasPortValidationMessage = !string.IsNullOrWhiteSpace(PortValidationMessage);

            // 与实机模式同口径：只统计已启用设备，关闭温湿度/电源后分母同步减少。
            int enabledCount = 3 + (EnableTempHumiSensor ? 1 : 0) + (EnablePowerSupply ? 1 : 0) + (EnableAcPowerSource ? 1 : 0);
            DetectedPortsSummary = Loc.F("SysMockEnabledSummary", "{0} simulated device(s) enabled", enabledCount);
            PortOverviewState = "Mock";
            OverviewBadgeText = Loc.T("SysOverviewMockBadge", "Mock mode");
            ReadyDevicesFractionText = $"{enabledCount} / {enabledCount}";
            ReadyDevicesRatio = 100;
            HasDevicesIssue = false;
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

        // 设置页期间监控已暂停并断开硬件，这里不再展示过期的“在线/离线”摘要；
        // 真正的连通性由「测试串口连通」按需探测并显示在 PortTestSummary。
        ConnectionErrorTip = _hardware == null
            ? string.Empty
            : _hardware.LastConnectionErrors.Count == 0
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
