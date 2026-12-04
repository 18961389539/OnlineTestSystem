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

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class ModelSettingsViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly LegacyImporter _importer;
    private readonly HardwareManager? _hardware;
    private readonly HashSet<string> _detectedPorts = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<VacuumModelSetting> Models { get; } = new();
    public ObservableCollection<string> AvailablePorts { get; } = new();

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
    [ObservableProperty] private bool _unitIsLiterPerSec = true;
    public bool UnitIsM3PerMin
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
    public string FlowUnitLabel => UnitIsLiterPerSec ? "L/s" : "m3/min";

    partial void OnUnitIsLiterPerSecChanged(bool value)
    {
        OnPropertyChanged(nameof(UnitIsM3PerMin));
        OnPropertyChanged(nameof(FlowUnitLabel));
    }

    // 现代化附加配置（串口/模拟模式/语言）
    [ObservableProperty] private bool _useMockHardware = true;
    [ObservableProperty] private string _com4I4D = "COM1";
    [ObservableProperty] private string _com871XC = "COM2";
    [ObservableProperty] private string _com218A = "COM3";
    [ObservableProperty] private string _comDwsp = "COM4";
    [ObservableProperty] private bool _enableTempHumiSensor;
    [ObservableProperty] private bool _legacyDivideMaxHBy3 = true;
    [ObservableProperty] private string _selectedLanguage = "en-US";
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

    public ModelSettingsViewModel(OnlineTestRepository repo, LegacyImporter importer, HardwareManager? hardware = null)
    {
        _repo = repo;
        _importer = importer;
        _hardware = hardware;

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
                nameof(Com4I4DStatus) or nameof(Com871XCStatus) or nameof(Com218AStatus) or nameof(ComDwspStatus)))
            {
                IsDirty = true;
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
            var stats = await _repo.GetShiftStatisticsAsync();

            ApplyModelToFields(active);
            UseBarcode = stats.UseSn;

            EnableOpenTest = runtime.EnableOpenTest;
            EnableEta1Test = runtime.EnableEta1Test;
            EnableEta2Test = runtime.EnableEta2Test;
            EnableEta3Test = runtime.EnableEta3Test;
            EnableVacTest = runtime.EnableVacTest;

            UseMockHardware = runtime.UseMockHardware;
            Com4I4D = runtime.Com4I4D;
            Com871XC = runtime.Com871XC;
            Com218A = runtime.Com218A;
            ComDwsp = runtime.ComDwsp;
            EnableTempHumiSensor = runtime.EnableTempHumiSensor;
            LegacyDivideMaxHBy3 = runtime.LegacyDivideMaxHBy3;
            SelectedLanguage = runtime.Language;

            await QueryModelsAsync();
            RefreshDetectedPorts(); // 把 DB 里配置但当前未检测到的端口补回下拉，避免选中项丢失
            RefreshPortDiagnostics();
            IsDirty = false;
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
    }

    private VacuumModelSetting BuildModelFromFields() => new()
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
        AddTime = DateTime.Now
    };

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
        error = string.Empty;
        return true;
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
        var succeeded = RefreshDetectedPorts();
        RefreshPortDiagnostics();
        if (succeeded)
            SetStatusNotice(Loc.F("MsgPortsRefreshed", "Serial ports refreshed: {0} detected.", _detectedPorts.Count));
    }

    private void RefreshPortDiagnostics()
    {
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
            PortValidationMessage = Loc.F("MsgPortConfigWarning", "⚠ {0} port(s) not detected — check wiring or refresh", missing);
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
        await _repo.SaveOrUpdateModelAsync(model);
        await PersistActiveRuntimeAsync();
        await QueryModelsAsync();
        SetStatusNotice(Loc.F("MsgModelSaved", "Saved model: {0}", model.ModelName));
        return true;
    }

    [RelayCommand]
    public async Task DeleteSelectedModelAsync()
    {
        if (SelectedModelRow == null) return;
        string deletedName = SelectedModelRow.ModelName;
        int deletedId = SelectedModelRow.Id;
        await _repo.DeleteModelAsync(deletedId);
        await QueryModelsAsync();
        if (string.Equals(ModelName.Trim(), deletedName, StringComparison.OrdinalIgnoreCase))
        {
            var active = await _repo.GetActiveModelAsync();
            _isLoading = true;
            try
            {
                ApplyModelToFields(active);
                IsDirty = false;
            }
            finally
            {
                _isLoading = false;
            }
        }
        SetStatusNotice(Loc.F("MsgModelDeleted", "Deleted model: {0}", deletedName));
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
        await PersistActiveRuntimeAsync();
        SetStatusNotice(Loc.F("MsgModelSelected", "Selected active model: {0}", ModelName));
        return true;
    }

    [RelayCommand]
    public async Task<bool> ConfirmCombinationAsync()
    {
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error, isError: true); return false; }
        if (!ValidatePortSettings(out var portError)) { SetStatusNotice(portError, isError: true); return false; }
        await PersistActiveRuntimeAsync();
        SetStatusNotice(Loc.T("MsgCombinationSaved", "Test combination & runtime settings saved."));
        return true;
    }

    public void ShowValidationNotice(string message) => SetStatusNotice(message, isError: true);

    private void SetStatusNotice(string message, bool isError = false)
    {
        StatusNotice = message;
        StatusNoticeBrush = isError ? ErrorBrush : OkBrush;
    }

    public async Task PersistActiveRuntimeAsync()
    {
        var current = await _repo.GetRuntimeSettingsAsync();
        current.ActiveModelName = ModelName.Trim();
        current.EnableOpenTest = EnableOpenTest;
        current.EnableEta1Test = EnableEta1Test;
        current.EnableEta2Test = EnableEta2Test;
        current.EnableEta3Test = EnableEta3Test;
        current.EnableVacTest = EnableVacTest;
        current.UseMockHardware = UseMockHardware;
        current.Com4I4D = Com4I4D;
        current.Com871XC = Com871XC;
        current.Com218A = Com218A;
        current.ComDwsp = ComDwsp;
        current.EnableTempHumiSensor = EnableTempHumiSensor;
        current.LegacyDivideMaxHBy3 = LegacyDivideMaxHBy3;
        current.Language = SelectedLanguage;

        await _repo.SaveRuntimeSettingsAsync(current);
        await _repo.SaveShiftUseSnAsync(UseBarcode);
        await _repo.SaveOrUpdateModelAsync(BuildModelFromFields());
        App.ApplyLanguage(SelectedLanguage);
        IsDirty = false;
    }

    public async Task<LegacyImportResult> ImportLegacyAsync(string folderPath)
    {
        var result = await _importer.ImportFromLegacyDirectoryAsync(folderPath);
        await LoadAsync();
        return result;
    }
}
