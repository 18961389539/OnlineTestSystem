using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO.Ports;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class ModelSettingsViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly LegacyImporter _importer;
    private readonly HardwareManager? _hardware;
    private readonly LabelPrintService? _labelPrinter;
    private readonly AuditLogger? _audit;
    private readonly HashSet<string> _detectedPorts = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<VacuumModelSetting> Models { get; } = new();
    /// <summary>机种表为空时展示统一空状态，并提供重新查询入口。</summary>
    public bool HasModels => Models.Count > 0;
    public ObservableCollection<string> AvailablePorts { get; } = new();

    /// <summary>系统已安装的打印队列，供标签打印机下拉选择。</summary>
    public ObservableCollection<string> AvailablePrinters { get; } = new();

    /// <summary>单个串口的配置诊断结果（文案 + 颜色），随配置变化实时刷新。</summary>
    public sealed record PortStatus(string Text, Brush Brush);

    /// <summary>机型列表的过滤视图，DataGrid 绑定它而非原始集合。</summary>
    public ICollectionView ModelView { get; }

    [ObservableProperty] private string _modelFilter = string.Empty;

    partial void OnModelFilterChanged(string value) => ModelView.Refresh();

    [ObservableProperty] private VacuumModelSetting? _selectedModelRow;
    [ObservableProperty] private bool _isAdminLoggedIn;

    // 表单编辑字段
    [ObservableProperty] private string _modelName = string.Empty;
    [ObservableProperty] private int _lineNum = 1;
    [ObservableProperty] private double _openPowerLo;
    [ObservableProperty] private double _openPowerHi;
    [ObservableProperty] private double _p2Lo;
    [ObservableProperty] private double _p2Hi;
    [ObservableProperty] private double _pHosize;
    [ObservableProperty] private double _pHosize2;
    [ObservableProperty] private double _pHosize3;
    [ObservableProperty] private double _openCurLo;
    [ObservableProperty] private double _openCurHi;
    [ObservableProperty] private double _openHosize;
    [ObservableProperty] private int _ngTime = 2;

    [ObservableProperty] private double _qLo;
    [ObservableProperty] private double _qHi;
    [ObservableProperty] private double _efficLo;
    [ObservableProperty] private double _efficHi;
    [ObservableProperty] private double _rotateVol;
    [ObservableProperty] private double _vacuumLo;
    [ObservableProperty] private double _vacuumHi;

    [ObservableProperty] private int _qTime;
    [ObservableProperty] private int _etaTime;
    [ObservableProperty] private int _etaTime2;
    [ObservableProperty] private int _etaTime3;
    [ObservableProperty] private int _vacTime;

    [ObservableProperty] private bool _useBarcode;
    [ObservableProperty] private bool _enableOpenTest;
    [ObservableProperty] private bool _enableEta1Test;
    [ObservableProperty] private bool _enableEta2Test;
    [ObservableProperty] private bool _enableEta3Test;
    [ObservableProperty] private bool _enableVacTest;
    [ObservableProperty] private bool _unitIsLiterPerSec = true;    public bool UnitIsM3PerMin
    {
        get => !UnitIsLiterPerSec;
        set
        {
            if (UnitIsLiterPerSec != !value)
            {
                UnitIsLiterPerSec = !value;
                OnPropertyChanged(nameof(UnitIsM3PerMin));
                OnPropertyChanged(nameof(FlowUnitLabel));
            }
        }
    }
    public string FlowUnitLabel => UnitIsLiterPerSec ? "L/s" : "m³/min";

    partial void OnUnitIsLiterPerSecChanged(bool value)
    {
        OnPropertyChanged(nameof(UnitIsM3PerMin));
        OnPropertyChanged(nameof(FlowUnitLabel));
    }

    // ── 测试口径（随配方）──────────────────────────────────────────────
    // 这三项不参与判限，但直接改变算出来的 Q / 功率 / 电流 / 真空值，
    // 因此与限值一样属于「机型参数」，而不是工位设置。

    /// <summary>低于该电压视为 DC 机型，测量值需乘以串联系数。</summary>
    [ObservableProperty] private double _dcVoltageThreshold = 60;
    [ObservableProperty] private double _dcSeriesMultiplier = 2;

    /// <summary>
    /// 标定档绑定的界面值。"Auto" = 按实测电压自动选档（&gt;150V → Amend3a，≤150V → Amend3b），
    /// 与升级前行为一致；指定档名则本机型固定使用该套系数。
    /// 落库时空串表示 Auto —— 与 <see cref="VacuumModelSetting.CalibrationProfileKey"/> 的语义一致。
    /// </summary>
    [ObservableProperty] private string _calibrationProfileKey = AutoCalibrationKey;

    /// <summary>下拉里的 "Auto" 哨兵值；空串在 ComboBox 里会表现为「未选中」，故界面上不直接用空串。</summary>
    public const string AutoCalibrationKey = "Auto";

    public ObservableCollection<CalibrationOption> CalibrationOptions { get; } = new();

    public sealed record CalibrationOption(string Key, string Label);

    // 现代化附加配置（串口/模拟模式/语言）
    [ObservableProperty] private bool _useMockHardware = true;
    [ObservableProperty] private string _com4I4D = "COM1";
    [ObservableProperty] private string _com871XC = "COM2";
    [ObservableProperty] private string _com218A = "COM3";
    [ObservableProperty] private string _comDwsp = "COM4";
    [ObservableProperty] private bool _enableTempHumiSensor;
    [ObservableProperty] private bool _legacyDivideMaxHBy3 = true;
    [ObservableProperty] private string _selectedLanguage = "en-US";

    // 报告与标签
    [ObservableProperty] private string _labelPrinterName = string.Empty;
    [ObservableProperty] private double _labelWidthMm = 60;
    [ObservableProperty] private double _labelHeightMm = 40;
    [ObservableProperty] private bool _autoPrintLabel;
    [ObservableProperty] private bool _isResultSoundEnabled = App.IsResultSoundEnabled;

    partial void OnIsResultSoundEnabledChanged(bool value) => App.SetResultSoundEnabled(value);

    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private Brush _statusNoticeBrush = Brushes.Gray;

    // 串口诊断（只读展示，不参与 Dirty 判定）
    [ObservableProperty] private PortStatus _com4I4DStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _com871XCStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _com218AStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private PortStatus _comDwspStatus = new(string.Empty, Brushes.Gray);
    [ObservableProperty] private string _portValidationMessage = string.Empty;
    [ObservableProperty] private Brush _portValidationBrush = Brushes.Gray;
    [ObservableProperty] private string _connectionSummary = string.Empty;
    [ObservableProperty] private string _connectionErrorTip = string.Empty;
    [ObservableProperty] private Brush _connectionSummaryBrush = Brushes.Gray;

    private bool _isLoading;
    public bool IsDirty { get; private set; }

    public ModelSettingsViewModel(
        OnlineTestRepository repo,
        LegacyImporter importer,
        HardwareManager? hardware = null,
        LabelPrintService? labelPrinter = null,
        AuditLogger? audit = null)
    {
        _repo = repo;
        _importer = importer;
        _hardware = hardware;
        _labelPrinter = labelPrinter;
        _audit = audit;

        Models.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasModels));

        PopulateCalibrationOptions();

        ModelView = CollectionViewSource.GetDefaultView(Models);
        ModelView.Filter = obj =>
        {
            if (obj is not VacuumModelSetting m || string.IsNullOrWhiteSpace(ModelFilter)) return true;
            return m.ModelName.Contains(ModelFilter, StringComparison.OrdinalIgnoreCase)
                || m.LineNum.ToString().Contains(ModelFilter, StringComparison.OrdinalIgnoreCase);
        };

        PropertyChanged += (_, e) =>
        {
            // 改串口配置/启用状态立即刷新诊断与连接状态，让用户保存前就看到问题。
            if (e.PropertyName is nameof(Com4I4D) or nameof(Com871XC) or nameof(Com218A)
                or nameof(ComDwsp) or nameof(EnableTempHumiSensor) or nameof(UseMockHardware))
            {
                RefreshPortDiagnostics();
            }

            if (!_isLoading && e.PropertyName is not (
                nameof(ModelFilter) or nameof(SelectedModelRow) or nameof(IsAdminLoggedIn) or nameof(StatusNotice) or nameof(StatusNoticeBrush) or
                nameof(FlowUnitLabel) or nameof(UnitIsM3PerMin) or nameof(PortValidationMessage) or
                nameof(PortValidationBrush) or nameof(ConnectionSummary) or nameof(ConnectionErrorTip) or nameof(ConnectionSummaryBrush) or
                nameof(Com4I4DStatus) or nameof(Com871XCStatus) or nameof(Com218AStatus) or nameof(ComDwspStatus)
                or nameof(IsResultSoundEnabled) or nameof(IsDirty)))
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
            RefreshDetectedPorts();

            var active = await _repo.GetActiveModelAsync();
            var runtime = await _repo.GetRuntimeSettingsAsync();

            // 测试项开关 / 真空口径 / DC 缩放 / 条码 / 标签尺寸 / 标定档绑定
            // 自 v2 起全部随配方走，因此统一由 ApplyModelToFields 填表。
            ApplyModelToFields(active);

            if (active.Id == 0)
            {
                // 库里还没有任何配方：用全局列作为出厂默认值引导一次，
                // 否则所有开关都是 false，用户无法开始第一次测试。
#pragma warning disable CS0618 // 合法用途：仅在此处把全局列读成「新配方的默认值」
                EnableOpenTest = runtime.EnableOpenTest;
                EnableEta1Test = runtime.EnableEta1Test;
                EnableEta2Test = runtime.EnableEta2Test;
                EnableEta3Test = runtime.EnableEta3Test;
                EnableVacTest = runtime.EnableVacTest;
                LegacyDivideMaxHBy3 = runtime.LegacyDivideMaxHBy3;
                DcVoltageThreshold = runtime.DcVoltageThreshold;
                DcSeriesMultiplier = runtime.DcSeriesMultiplier;
                LabelWidthMm = runtime.LabelWidthMm;
                LabelHeightMm = runtime.LabelHeightMm;
                AutoPrintLabel = runtime.AutoPrintLabel;
#pragma warning restore CS0618
            }

            UseMockHardware = runtime.UseMockHardware;
            Com4I4D = runtime.Com4I4D;
            Com871XC = runtime.Com871XC;
            Com218A = runtime.Com218A;
            ComDwsp = runtime.ComDwsp;
            EnableTempHumiSensor = runtime.EnableTempHumiSensor;
            SelectedLanguage = runtime.Language;

            // 打印机队列属于工位（一台机器一台标签机）；尺寸属于配方。
            LabelPrinterName = runtime.LabelPrinterName ?? string.Empty;
            RefreshPrinters();

            await QueryModelsAsync();
            RefreshDetectedPorts(); // 把 DB 里配置但当前未检测到的端口补回下拉，避免选中项丢失
            RefreshPortDiagnostics();
            IsDirty = false;
            OnPropertyChanged(nameof(IsDirty));
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void ApplyModelToFields(VacuumModelSetting m)
    {
        ModelName = m.ModelName;
        LineNum = m.LineNum;
        OpenPowerLo = m.OpenPowerLo;
        OpenPowerHi = m.OpenPowerHi;
        P2Lo = m.P2Lo;
        P2Hi = m.P2Hi;
        PHosize = m.PHosize;
        PHosize2 = m.PHosize2;
        PHosize3 = m.PHosize3;
        OpenCurLo = m.OpenCurLo;
        OpenCurHi = m.OpenCurHi;
        OpenHosize = m.OpenHosize;
        NgTime = m.NgTime;
        QLo = m.QLo;
        QHi = m.QHi;
        EfficLo = m.EfficLo;
        EfficHi = m.EfficHi;
        RotateVol = m.RotateVol;
        VacuumLo = m.VacuumLo;
        VacuumHi = m.VacuumHi;
        QTime = m.QTime;
        EtaTime = m.EtaTime;
        EtaTime2 = m.EtaTime2;
        EtaTime3 = m.EtaTime3;
        VacTime = m.VacTime;
        UnitIsLiterPerSec = m.UnitIsLiterPerSec;

        // 随配方走的测试口径
        EnableOpenTest = m.EnableOpenTest;
        EnableEta1Test = m.EnableEta1Test;
        EnableEta2Test = m.EnableEta2Test;
        EnableEta3Test = m.EnableEta3Test;
        EnableVacTest = m.EnableVacTest;
        LegacyDivideMaxHBy3 = m.LegacyDivideMaxHBy3;
        DcVoltageThreshold = m.DcVoltageThreshold > 0 ? m.DcVoltageThreshold : 60;
        DcSeriesMultiplier = m.DcSeriesMultiplier > 0 ? m.DcSeriesMultiplier : 1;
        UseBarcode = m.UseBarcode;
        LabelWidthMm = m.LabelWidthMm > 0 ? m.LabelWidthMm : 60;
        LabelHeightMm = m.LabelHeightMm > 0 ? m.LabelHeightMm : 40;
        AutoPrintLabel = m.AutoPrintLabel;
        CalibrationProfileKey = string.IsNullOrWhiteSpace(m.CalibrationProfileKey)
            ? AutoCalibrationKey
            : m.CalibrationProfileKey;
    }

    /// <summary>
    /// 表单 → 配方实体。公开是为了让单测能直接验证「界面值到落库值的映射」
    /// （尤其是标定档的 Auto↔空串 转换），而不必走带副作用的整条保存链。
    /// </summary>
    public VacuumModelSetting BuildModelFromFields() => new()
    {
        ModelName = ModelName.Trim(),
        LineNum = LineNum,
        OpenPowerLo = OpenPowerLo,
        OpenPowerHi = OpenPowerHi,
        P2Lo = P2Lo,
        P2Hi = P2Hi,
        PHosize = PHosize,
        PHosize2 = PHosize2,
        PHosize3 = PHosize3,
        OpenCurLo = OpenCurLo,
        OpenCurHi = OpenCurHi,
        OpenHosize = OpenHosize,
        NgTime = NgTime,
        QLo = QLo,
        QHi = QHi,
        EfficLo = EfficLo,
        EfficHi = EfficHi,
        RotateVol = RotateVol,
        VacuumLo = VacuumLo,
        VacuumHi = VacuumHi,
        QTime = QTime,
        EtaTime = EtaTime,
        EtaTime2 = EtaTime2,
        EtaTime3 = EtaTime3,
        VacTime = VacTime,
        UnitIsLiterPerSec = UnitIsLiterPerSec,
        EnableOpenTest = EnableOpenTest,
        EnableEta1Test = EnableEta1Test,
        EnableEta2Test = EnableEta2Test,
        EnableEta3Test = EnableEta3Test,
        EnableVacTest = EnableVacTest,
        LegacyDivideMaxHBy3 = LegacyDivideMaxHBy3,
        DcVoltageThreshold = DcVoltageThreshold,
        DcSeriesMultiplier = DcSeriesMultiplier,
        UseBarcode = UseBarcode,
        LabelWidthMm = LabelWidthMm,
        LabelHeightMm = LabelHeightMm,
        AutoPrintLabel = AutoPrintLabel,
        CalibrationProfileKey = ToStoredCalibrationKey(CalibrationProfileKey),
        AddTime = DateTime.Now
    };

    /// <summary>界面值 → 落库值：Auto/空 都归为空串（引擎按实测电压自动选档）。</summary>
    private static string ToStoredCalibrationKey(string? uiValue)
        => string.IsNullOrWhiteSpace(uiValue)
           || string.Equals(uiValue, AutoCalibrationKey, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : uiValue.Trim();

    public bool ValidateModelFields(out string error)
    {
        if (string.IsNullOrWhiteSpace(ModelName))
        {
            error = Loc.T("ValModelNameRequired", "Model Name is required.");
            return false;
        }
        if (!EnableOpenTest && !EnableEta1Test && !EnableEta2Test && !EnableEta3Test && !EnableVacTest)
        {
            error = Loc.T("ValNoTestSteps", "Enable at least one test step.");
            return false;
        }
        if (RotateVol <= 0)
        {
            error = Loc.T("ValRatedVoltage", "Rated Voltage must be greater than 0.");
            return false;
        }
        if (OpenHosize <= 0 || PHosize <= 0)
        {
            error = Loc.T("ValAperture", "Open Aperture and Efficiency1 Hole must be greater than 0.");
            return false;
        }
        if (QTime < 1 || EtaTime < 1 || VacTime < 1 || NgTime < 0)
        {
            error = Loc.T("ValTestTimes", "Test times must be >= 1s and Alarm Duration >= 0s.");
            return false;
        }
        if (OpenPowerLo > OpenPowerHi || QLo > QHi || OpenCurLo > OpenCurHi ||
            P2Lo > P2Hi || EfficLo > EfficHi || VacuumLo > VacuumHi)
        {
            error = Loc.T("ValLimits", "Lower limit (Lo) cannot exceed upper limit (Hi).");
            return false;
        }
        if (LabelWidthMm is < 20 or > 150 || LabelHeightMm is < 15 or > 150)
        {
            error = Loc.T("ValLabelSize", "Label size must be 20-150 mm wide and 15-150 mm high.");
            return false;
        }
        if (DcVoltageThreshold <= 0 || DcSeriesMultiplier < 1)
        {
            error = Loc.T("ValDcSettings", "DC threshold must be greater than 0 and series multiplier must be at least 1.");
            return false;
        }
        // 配置包导入校验会拦非法档名，前端也得拦：否则手输一个不存在的档名
        // 能存进配方，直到开测时引擎才发现（或悄悄回落到自动选档）。
        if (!string.IsNullOrWhiteSpace(CalibrationProfileKey)
            && CalibrationProfileKey != AutoCalibrationKey
            && CalibrationOptions.All(o => !string.Equals(o.Key, CalibrationProfileKey, StringComparison.Ordinal)))
        {
            error = Loc.F("ValCalibrationKey",
                "Unknown calibration profile '{0}'. Pick Auto or one of the installed profiles.",
                CalibrationProfileKey);
            return false;
        }
        error = string.Empty;
        return true;
    }

    /// <summary>刷新打印队列列表；打印服务不可用时保留手输的队列名。</summary>
    [RelayCommand]
    public void RefreshPrinters()
    {
        if (_labelPrinter == null) return;

        string current = LabelPrinterName;
        var printers = _labelPrinter.GetInstalledPrinters();

        AvailablePrinters.Clear();
        foreach (var name in printers) AvailablePrinters.Add(name);

        // 配置了但当前未安装的打印机补回列表，避免打开页面就被清空
        if (!string.IsNullOrWhiteSpace(current)
            && !AvailablePrinters.Any(x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase)))
        {
            AvailablePrinters.Insert(0, current);
        }
    }

    // ---- 串口配置诊断 ----
    private static Brush OkBrush => ThemeBrush.Get("Brush.Pass", 0xFF0072B2);            // 蓝：正常
    private static Brush WarnBrush => ThemeBrush.Get("Brush.Warning", 0xFFB45309);       // 琥珀：未检测到
    private static Brush ErrorBrush => ThemeBrush.Get("Brush.Fail", 0xFFD55E00);         // 朱红：配置错误
    private static Brush IdleBrush => ThemeBrush.Get("Brush.TextDisabled", 0xFF6B7280);  // 灰：未启用/未知

    private sealed record PortCheck(string Device, string Port, string State, string? Detail);

    private static bool IsValidPortName(string port) =>
        (port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && int.TryParse(port[3..], out var n) && n > 0)
        || port.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsPort(IEnumerable<string> source, string port) =>
        source.Any(x => string.Equals(x, port, StringComparison.OrdinalIgnoreCase));

    /// <summary>四路串口统一检查：空值/格式/重复是硬错误，未检测到只警告（允许预配置未插上的设备）。</summary>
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
            if (!required) { result.Add(new PortCheck(device, string.Empty, "Disabled", null)); continue; }
            var port = (value ?? string.Empty).Trim();
            if (port.Length == 0) { result.Add(new PortCheck(device, port, "Empty", null)); continue; }
            if (!IsValidPortName(port)) { result.Add(new PortCheck(device, port, "Invalid", null)); continue; }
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

    /// <summary>保存前拦截端口配置错误，避免"下次启动才知道填错"。</summary>
    public bool ValidatePortSettings(out string error)
    {
        // 仿真模式不依赖物理串口，COM 配置只作为下次切回实机时的预配置保留。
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

    private PortStatus StatusFor(PortCheck c) => c.State switch
    {
        "Ok" => new PortStatus(Loc.T("PortStatusOk", "✓ available"), OkBrush),
        "Missing" => new PortStatus(Loc.T("PortStatusMissing", "! not detected"), WarnBrush),
        "Empty" => new PortStatus(Loc.T("PortStatusEmpty", "✗ not configured"), ErrorBrush),
        "Invalid" => new PortStatus(Loc.T("PortStatusInvalid", "✗ invalid name"), ErrorBrush),
        "Duplicate" => new PortStatus(Loc.F("PortStatusDuplicate", "✗ duplicate of {0}", c.Detail ?? string.Empty), ErrorBrush),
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
        foreach (var p in detected)
            if (!string.IsNullOrWhiteSpace(p)) _detectedPorts.Add(p.Trim());

        // 实际检测到的 + 已配置但当前未检测的（保留选中项）+ COM1~COM6 常用兜底
        var configured = new[] { Com4I4D, Com871XC, Com218A, ComDwsp }
            .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray();
        AvailablePorts.Clear();
        foreach (var p in _detectedPorts.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            if (!ContainsPort(AvailablePorts, p)) AvailablePorts.Add(p);
        foreach (var p in configured)
            if (!ContainsPort(AvailablePorts, p)) AvailablePorts.Add(p);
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

    /// <summary>语言切换后刷新由 C# 计算的文案（端口状态、汇总行、风量单位）。</summary>
    public void RefreshLocalizedText()
    {
        RefreshPortDiagnostics();
        OnPropertyChanged(nameof(FlowUnitLabel));
    }

    private void RefreshPortDiagnostics()
    {
        if (UseMockHardware)
        {
            var mockStatus = new PortStatus(Loc.T("PortStatusMock", "● simulated"), OkBrush);
            Com4I4DStatus = mockStatus;
            Com871XCStatus = mockStatus;
            Com218AStatus = mockStatus;
            ComDwspStatus = mockStatus;
            PortValidationMessage = Loc.T("MsgMockPortConfig", "Mock hardware is active — all four devices are simulated; no wiring or serial ports are required.");
            PortValidationBrush = OkBrush;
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

        var bad = checks.FirstOrDefault(c => c.State is "Empty" or "Invalid" or "Duplicate");
        int missing = checks.Count(c => c.State == "Missing");
        if (bad != null)
        {
            PortValidationMessage = Loc.F("MsgPortConfigError", "✗ {0}: check serial port configuration", bad.Device);
            PortValidationBrush = ErrorBrush;
        }
        else if (missing > 0)
        {
            // 每个端口卡片已经显示“未检测到”，这里不再重复一条琥珀色汇总，避免同一故障出现三层提示。
            PortValidationMessage = string.Empty;
            PortValidationBrush = WarnBrush;
        }
        else
        {
            PortValidationMessage = Loc.T("MsgPortConfigOk", "✓ Serial port configuration OK");
            PortValidationBrush = OkBrush;
        }

        // 当前连接状态：直接读硬件管理器里 4 个设备的实时 IsConnected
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

    [RelayCommand]
    public async Task QueryModelsAsync()
    {
        var list = await _repo.GetAllModelsAsync();
        Models.Clear();
        foreach (var item in list) Models.Add(item);
    }

    [RelayCommand]
    public async Task<bool> SaveModelAsync()
    {
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error, isError: true); return false; }
        if (!ValidatePortSettings(out var portError)) { SetStatusNotice(portError, isError: true); return false; }
        var model = BuildModelFromFields();
        var beforeModel = await _repo.GetModelByNameAsync(model.ModelName);
        var beforeSettings = await _repo.GetRuntimeSettingsAsync();
        var settings = BuildRuntimeSettings(await _repo.GetRuntimeSettingsAsync());

        var audits = new List<AuditEntry>();
        if (_audit != null)
        {
            audits.Add(_audit.Create(AuditActions.SaveModel, model.ModelName, beforeModel, model));
            audits.Add(_audit.Create(AuditActions.SaveRuntimeSettings, "runtime_settings", beforeSettings, settings));
        }

        try
        {
            await _repo.SaveModelConfigurationAsync(model, settings, audits);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save model configuration failed");
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
            return false;
        }

        await QueryModelsAsync();
        App.ApplyLanguage(SelectedLanguage);
        // 资源字典刚换过，下拉文案要跟着重算（否则仍是切语言前的旧文案）
        RefreshCalibrationOptionLabels();
        IsDirty = false;
        OnPropertyChanged(nameof(IsDirty));
        SetStatusNotice(Loc.F("MsgModelSaved", "Saved model: {0}", model.ModelName));

        if (_audit != null && audits.Count > 0)
            await _audit.AnchorAsync(audits[^1]);
        return true;
    }

    [RelayCommand]
    public async Task DeleteSelectedModelAsync()
    {
        if (SelectedModelRow == null) return;
        string deletedName = SelectedModelRow.ModelName;
        int deletedId = SelectedModelRow.Id;
        var before = await _repo.GetModelByNameAsync(deletedName);
        var audit = _audit?.Create(AuditActions.DeleteModel, deletedName, before);

        try
        {
            if (!await _repo.DeleteModelWithAuditAsync(deletedId, audit))
                return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Delete model {Model} failed", deletedName);
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
            return;
        }

        await QueryModelsAsync();
        if (string.Equals(ModelName.Trim(), deletedName, StringComparison.OrdinalIgnoreCase))
        {
            var active = await _repo.GetActiveModelAsync();
            _isLoading = true;
            try
            {
                ApplyModelToFields(active);
                IsDirty = false;
                OnPropertyChanged(nameof(IsDirty));
            }
            finally
            {
                _isLoading = false;
            }
        }
        SetStatusNotice(Loc.F("MsgModelDeleted", "Deleted model: {0}", deletedName));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
    }

    [RelayCommand]
    public async Task<bool> SelectModelAsync()
    {
        if (SelectedModelRow != null)
        {
            _isLoading = true;
            try
            {
                ApplyModelToFields(SelectedModelRow);
            }
            finally
            {
                _isLoading = false;
            }
        }
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error, isError: true); return false; }
        if (!ValidatePortSettings(out var portError)) { SetStatusNotice(portError, isError: true); return false; }
        if (!await PersistActiveRuntimeAsync()) return false;
        SetStatusNotice(Loc.F("MsgModelSelected", "Selected active model: {0}", ModelName));
        return true;
    }

    [RelayCommand]
    public async Task<bool> ConfirmCombinationAsync()
    {
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error, isError: true); return false; }
        if (!ValidatePortSettings(out var portError)) { SetStatusNotice(portError, isError: true); return false; }
        if (!await PersistActiveRuntimeAsync()) return false;
        SetStatusNotice(Loc.T("MsgCombinationSaved", "Test combination & runtime settings saved."));
        return true;
    }

    public void ShowValidationNotice(string message) => SetStatusNotice(message, isError: true);

    private void PopulateCalibrationOptions()
    {
        CalibrationOptions.Add(new CalibrationOption(AutoCalibrationKey, Loc.T("CalibAuto", "Auto (by measured voltage)")));
        CalibrationOptions.Add(new CalibrationOption("Amend3a", "Amend3a (>150 V)"));
        CalibrationOptions.Add(new CalibrationOption("Amend3b", "Amend3b (≤150 V)"));
    }

    /// <summary>
    /// 语言切换后重算下拉文案。ComboBox 用 Label 显示，文本在构造时就固化了，
    /// 不重建的话切到德文后下拉还是旧语言（要重开页面才更新）。
    /// 重建会短暂清空 ItemsSource，因此要恢复选中项，并且不能把它记成用户改动。
    /// </summary>
    public void RefreshCalibrationOptionLabels()
    {
        string selected = CalibrationProfileKey;
        bool wasDirty = IsDirty;

        CalibrationOptions.Clear();
        PopulateCalibrationOptions();

        CalibrationProfileKey = selected;
        IsDirty = wasDirty;
        OnPropertyChanged(nameof(IsDirty));
    }

    private void SetStatusNotice(string message, bool isError = false)
    {
        StatusNotice = message;
        StatusNoticeBrush = isError ? ErrorBrush : OkBrush;
    }

    public async Task<bool> PersistActiveRuntimeAsync()
    {
        // 快照必须在改字段之前另取一份：仓储返回的是 AsNoTracking 实例，可安全当作「修改前」
        var before = await _repo.GetRuntimeSettingsAsync();
        var current = BuildRuntimeSettings(await _repo.GetRuntimeSettingsAsync());
        var audit = _audit?.Create(AuditActions.SaveRuntimeSettings, "runtime_settings", before, current);

        try
        {
            await _repo.SaveModelConfigurationAsync(
                BuildModelFromFields(), current, audit == null ? null : new[] { audit });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Persist runtime settings failed");
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
            return false;
        }

        App.ApplyLanguage(SelectedLanguage);
        RefreshCalibrationOptionLabels();
        IsDirty = false;
        OnPropertyChanged(nameof(IsDirty));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    private AppRuntimeSettings BuildRuntimeSettings(AppRuntimeSettings current)
    {
        // 只写真正的工位级设置；测试项开关 / 真空口径 / DC 缩放 / 条码 / 标签尺寸
        // 已归配方（BuildModelFromFields），这里再写会造出第二个真源。
        current.ActiveModelName = ModelName.Trim();
        current.UseMockHardware = UseMockHardware;
        current.Com4I4D = Com4I4D;
        current.Com871XC = Com871XC;
        current.Com218A = Com218A;
        current.ComDwsp = ComDwsp;
        current.EnableTempHumiSensor = EnableTempHumiSensor;
        current.Language = SelectedLanguage;
        current.LabelPrinterName = LabelPrinterName?.Trim() ?? string.Empty;
        return current;
    }

    public async Task<LegacyImportResult> ImportLegacyAsync(string folderPath)
    {
        var result = await _importer.ImportFromLegacyDirectoryAsync(folderPath);
        await LoadAsync();
        return result;
    }
}
