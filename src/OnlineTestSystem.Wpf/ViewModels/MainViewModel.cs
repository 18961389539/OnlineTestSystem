using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public enum WorkbenchPage
{
    TestBench,
    History,
    ModelSettings,
    CalibrationDebug,
    SystemSettings
}

public sealed record WorkflowStepItem(int Number, string Title, string State);

public partial class MainViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly HardwareManager _hw;
    private readonly TestEngine _engine;

    public AppRuntimeSettings RuntimeSettings { get; private set; } = new();
    public VacuumModelSetting ActiveModel { get; private set; } = new();

    [ObservableProperty] private string _temperatureText = "20.0";
    [ObservableProperty] private string _humidityText = "60.0";
    [ObservableProperty] private string _pressureText = "101.3";
    [ObservableProperty] private string _modelNameText = "C3003-B3";
    [ObservableProperty] private string _testTimeText = "0";
    [ObservableProperty] private string _flowUnitText = "L/s";

    // 上下限标签
    [ObservableProperty] private string _qUp = "100";
    [ObservableProperty] private string _qLo = "0";
    [ObservableProperty] private string _pUp = "800";
    [ObservableProperty] private string _pLo = "0";
    [ObservableProperty] private string _iUp = "10";
    [ObservableProperty] private string _iLo = "0";
    [ObservableProperty] private string _p2Hi = "900";
    [ObservableProperty] private string _p2Lo = "0";
    [ObservableProperty] private string _etaHi = "90";
    [ObservableProperty] private string _etaLo = "10";
    [ObservableProperty] private string _vacUp = "50";
    [ObservableProperty] private string _vacLo = "0";

    // 实时电参
    [ObservableProperty] private string _rtVoltage = "0.00";
    [ObservableProperty] private string _rtCurrent = "0.00";
    [ObservableProperty] private string _rtPower = "0.00";
    [ObservableProperty] private string _rtFrequency = "0";

    // 实测值与判定状态
    [ObservableProperty] private MeasuredField _openFlow = MeasuredField.Empty;
    [ObservableProperty] private MeasuredField _openPower = MeasuredField.Empty;
    [ObservableProperty] private MeasuredField _openCurrent = MeasuredField.Empty;
    [ObservableProperty] private MeasuredField _inletPower = MeasuredField.Empty;
    [ObservableProperty] private MeasuredField _inletEfficiency = MeasuredField.Empty;
    [ObservableProperty] private MeasuredField _maxVacuum = MeasuredField.Empty;

    [ObservableProperty] private string _overallDisplay = "--";
    [ObservableProperty] private JudgementStatus _overallStatus = JudgementStatus.NotTested;
    [ObservableProperty] private string _stepMessage = "Waiting Test ……";
    [ObservableProperty] private string _ngReasonText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecordSaveError))]
    private string _recordSaveError = string.Empty;

    public bool HasRecordSaveError => !string.IsNullOrEmpty(RecordSaveError);

    // 测试进度
    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private int _totalSteps;
    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private bool _hasProgress;

    // 产量统计 & 条码
    [ObservableProperty] private string _serialNumber = "0";
    [ObservableProperty] private string _totalNum = "0";
    [ObservableProperty] private string _okNum = "0";
    [ObservableProperty] private string _ngNum = "0";
    [ObservableProperty] private string _okPercent = "0%";
    [ObservableProperty] private string _barcodeInput = string.Empty;
    [ObservableProperty] private string _lastBarcode = string.Empty;
    [ObservableProperty] private bool _useBarcode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchPage))]
    private bool _isTesting;
    public bool CanSwitchPage => !IsTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTestBenchPage))]
    [NotifyPropertyChangedFor(nameof(IsHistoryPage))]
    [NotifyPropertyChangedFor(nameof(IsModelSettingsPage))]
    [NotifyPropertyChangedFor(nameof(IsCalibrationDebugPage))]
    [NotifyPropertyChangedFor(nameof(IsSystemSettingsPage))]
    private WorkbenchPage _currentPage = WorkbenchPage.TestBench;

    public bool IsTestBenchPage => CurrentPage == WorkbenchPage.TestBench;
    public bool IsHistoryPage => CurrentPage == WorkbenchPage.History;
    public bool IsModelSettingsPage => CurrentPage == WorkbenchPage.ModelSettings;
    public bool IsCalibrationDebugPage => CurrentPage == WorkbenchPage.CalibrationDebug;
    public bool IsSystemSettingsPage => CurrentPage == WorkbenchPage.SystemSettings;

    [ObservableProperty] private bool _isDarkTheme = App.IsDarkTheme;
    [ObservableProperty] private bool _isAdminUnlocked;
    [ObservableProperty] private string _currentLanguageLabel = "EN";

    public ObservableCollection<WorkflowStepItem> WorkflowSteps { get; } = new();
    public ObservableCollection<WaveformSample> WaveformSamples { get; } = new();
    private const int MaxWaveformPoints = 50;

    [ObservableProperty] private bool _isMockMode = true;
    [ObservableProperty] private bool _isMockPoweredOn;
    [ObservableProperty] private string _hardwareWarning = string.Empty;
    [ObservableProperty] private bool _hasHardwareWarning;
    [ObservableProperty] private bool _areHardwarePortsConnected;
    [ObservableProperty] private bool _hardwareStatusHealthy;
    [ObservableProperty] private bool? _isLiveElectricAvailable;
    [ObservableProperty] private string _hardwareConnectionStatus = string.Empty;
    [ObservableProperty] private string _hardwareConnectionDetails = string.Empty;
    [ObservableProperty] private string _lastMeterUpdateText = string.Empty;

    public Func<double, Task<bool>>? ConfirmVoltageMismatchHandler { get; set; }
    public Func<Task<string?>>? RequestBarcodeHandler { get; set; }
    public Func<Task<bool>>? ConfirmResetHandler { get; set; }

    public MainViewModel(OnlineTestRepository repo, HardwareManager hw, TestEngine engine)
    {
        _repo = repo;
        _hw = hw;
        _engine = engine;

        _hw.FrameLogged += msg => Log.Information("{HardwareFrame}", msg);
        _engine.LogMessage += msg => Log.Warning("{EngineLog}", msg);
        _engine.SnapshotUpdated += OnSnapshotUpdated;
        _engine.GetCurrentBarcode = () => BarcodeInput;
        _engine.IsUseBarcodeEnabled = () => UseBarcode;
        _engine.ConfirmVoltageMismatchAsync += diff =>
            ConfirmVoltageMismatchHandler != null ? ConfirmVoltageMismatchHandler(diff) : Task.FromResult(true);
        _engine.RequestBarcodeAsync += () =>
            RequestBarcodeHandler != null ? RequestBarcodeHandler() : Task.FromResult<string?>(null);
        _engine.TestCompletedAsync += OnTestCompletedAsync;
    }

    /// <param name="report">启动进度回调（阶段文案, 0~1），供 SplashWindow 显示真实进度。</param>
    public async Task InitializeAsync(Action<string, double>? report = null)
    {
        report?.Invoke(Loc.T("SplashLoadConfig", "Loading configuration..."), 0.35);
        await ReloadConfigurationAsync();

        report?.Invoke(Loc.T("SplashConnectHardware", "Connecting hardware..."), 0.65);
        var errors = await _hw.ApplySettingsAsync(RuntimeSettings, ActiveModel.RotateVol);
        IsLiveElectricAvailable = null;
        LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateHardwareWarning(errors);
        _engine.StartMonitor();

        report?.Invoke(Loc.T("SplashReady", "Ready"), 1.0);
    }

    public async Task ReloadConfigurationAsync()
    {
        RuntimeSettings = await _repo.GetRuntimeSettingsAsync();
        ActiveModel = await _repo.GetActiveModelAsync();
        var (a, b) = await _repo.GetCalibrationProfilesAsync();
        var stats = await _repo.GetShiftStatisticsAsync();

        _engine.UpdateConfiguration(ActiveModel, RuntimeSettings, a, b);

        IsMockMode = RuntimeSettings.UseMockHardware;
        IsMockPoweredOn = _hw.MockState.CleanerPoweredOn;
        ModelNameText = ActiveModel.ModelName;
        FlowUnitText = ActiveModel.UnitIsLiterPerSec ? "L/s" : "m3/min";

        QUp = ActiveModel.QHi.ToString("0.##");
        QLo = ActiveModel.QLo.ToString("0.##");
        PUp = ActiveModel.OpenPowerHi.ToString("0.##");
        PLo = ActiveModel.OpenPowerLo.ToString("0.##");
        IUp = ActiveModel.OpenCurHi.ToString("0.##");
        ILo = ActiveModel.OpenCurLo.ToString("0.##");
        P2Hi = ActiveModel.P2Hi.ToString("0.##");
        P2Lo = ActiveModel.P2Lo.ToString("0.##");
        EtaHi = ActiveModel.EfficHi.ToString("0.##");
        EtaLo = ActiveModel.EfficLo.ToString("0.##");
        VacUp = ActiveModel.VacuumHi.ToString("0.##");
        VacLo = ActiveModel.VacuumLo.ToString("0.##");
        CurrentLanguageLabel = RuntimeSettings.Language == "zh-CN" ? "中" : "EN";
        IsDarkTheme = App.IsDarkTheme;

        RefreshWorkflowSteps(0, TestPhase.Idle, JudgementStatus.NotTested);
        ApplyStats(stats);
    }

    public async Task PauseMonitoringAsync()
    {
        await _engine.StopMonitorAsync();
        await _hw.DisconnectAllAsync();
    }

    public async Task ResumeMonitoringAsync()
    {
        await ReloadConfigurationAsync();
        var errors = await _hw.ApplySettingsAsync(RuntimeSettings, ActiveModel.RotateVol);
        IsLiveElectricAvailable = null;
        LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateHardwareWarning(errors);
        _engine.StartMonitor();
    }

    private void UpdateHardwareWarning(IReadOnlyList<string> errors)
    {
        if (errors.Count == 0)
        {
            HasHardwareWarning = false;
            HardwareWarning = string.Empty;
        }
        else
        {
            HasHardwareWarning = true;
            string prefix = Loc.T("MsgHardwareOfflinePrefix", "Serial offline: ");
            HardwareWarning = prefix + string.Join(" | ", errors);
        }

        UpdateHardwareConnectionStatus();
    }

    private void UpdateHardwareConnectionStatus()
    {
        if (_hw.UseMock)
        {
            AreHardwarePortsConnected = false;
            HardwareStatusHealthy = false;
            HardwareConnectionStatus = string.Empty;
            HardwareConnectionDetails = string.Empty;
            return;
        }

        var ports = new (string Name, bool Connected, bool Enabled)[]
        {
            ("4I4D", _hw.IO.IsConnected, true),
            ("218A", _hw.Pressure.IsConnected, true),
            ("871XC", _hw.Electric.IsConnected, true),
            ("BDSWL", _hw.TempHumi.IsConnected, RuntimeSettings.EnableTempHumiSensor)
        };

        AreHardwarePortsConnected = ports
            .Where(port => port.Enabled)
            .All(port => port.Connected);
        HardwareStatusHealthy = AreHardwarePortsConnected && IsLiveElectricAvailable == true;

        string Mark(bool connected, bool enabled) => !enabled
            ? Loc.T("PortDisabledMark", "— disabled")
            : connected
                ? Loc.T("PortOnlineMark", "● online")
                : Loc.T("PortOfflineMark", "○ offline");

        HardwareConnectionStatus = Loc.T(
            !AreHardwarePortsConnected
                ? "TxtHardwarePortsMissing"
                : IsLiveElectricAvailable switch
                {
                    true => "TxtHardwarePortsOpen",
                    false => "TxtMeterNoResponse",
                    _ => "TxtMeterWaiting"
                },
            !AreHardwarePortsConnected
                ? "Serial port unavailable"
                : IsLiveElectricAvailable switch
                {
                    true => "Serial ports open · meter responding",
                    false => "Meter not responding",
                    _ => "Waiting for meter data"
                });
        HardwareConnectionDetails = string.Join(
            Environment.NewLine,
            ports.Select(port => $"{port.Name}: {Mark(port.Connected, port.Enabled)}"));
    }

    private void ApplyStats(ShiftStatistics stats)
    {
        SerialNumber = stats.SerialNumber;
        TotalNum = stats.TotalNum.ToString();
        OkNum = stats.OkNum.ToString();
        NgNum = stats.NgNum.ToString();
        OkPercent = $"{stats.OkPercent}%";
        UseBarcode = stats.UseSn;
    }

    private void OnSnapshotUpdated(TestSnapshot snap)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            TemperatureText = snap.Environment.Temperature.ToString("0.0");
            HumidityText = snap.Environment.Humidity.ToString("0.0");
            PressureText = snap.Environment.AtmosphericPressure.ToString("0.0");
            TestTimeText = snap.ElapsedSeconds.ToString();

            RtVoltage = snap.LiveElectric.Voltage.ToString("0.00");
            RtCurrent = snap.LiveElectric.Current.ToString("0.00");
            RtPower = snap.LiveElectric.Power.ToString("0.00");
            RtFrequency = snap.LiveElectric.Frequency.ToString("0");
            IsLiveElectricAvailable = snap.IsLiveElectricAvailable;
            if (snap.LiveElectricUpdatedAt is DateTimeOffset updatedAt)
            {
                LastMeterUpdateText = Loc.F(
                    "TxtLastMeterUpdate",
                    "Meter updated {0}",
                    updatedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            }
            UpdateHardwareConnectionStatus();

            OpenFlow = snap.OpenFlow;
            OpenPower = snap.OpenPower;
            OpenCurrent = snap.OpenCurrent;
            InletPower = snap.InletPower;
            InletEfficiency = snap.InletEfficiency;
            MaxVacuum = snap.MaxVacuum;

            OverallDisplay = snap.OverallDisplay;
            OverallStatus = snap.OverallStatus;
            StepMessage = snap.StepMessage;
            NgReasonText = BuildNgReasonText(snap);
            IsTesting = snap.Phase is TestPhase.StartingStep or TestPhase.WaitingStabilize or TestPhase.Sampling or TestPhase.SwitchingStep;

            StepIndex = snap.StepIndex;
            TotalSteps = snap.TotalSteps;
            HasProgress = IsTesting && snap.TotalSteps > 0;
            OverallProgress = HasProgress
                ? ((snap.StepIndex - 1) + snap.StepProgress) / snap.TotalSteps
                : 0;
            ProgressText = BuildProgressText(snap);

            RefreshWorkflowSteps(snap.StepIndex, snap.Phase, snap.OverallStatus);
            AppendWaveformSample(snap.LiveElectric);
        });
    }

    private void AppendWaveformSample(ElectricReading reading)
    {
        if (WaveformSamples.Count >= MaxWaveformPoints)
            WaveformSamples.RemoveAt(0);
        WaveformSamples.Add(new WaveformSample(reading.Power, reading.Current));
    }

    public void RefreshWorkflowSteps(int activeStepIndex, TestPhase phase, JudgementStatus overallStatus)
    {
        var defs = new List<string>(5);
        if (RuntimeSettings.EnableOpenTest) defs.Add(Loc.T("StepFullOpen", "Full Open Test"));
        if (RuntimeSettings.EnableEta1Test) defs.Add(Loc.T("StepEfficiency1", "Efficiency 1 Test"));
        if (RuntimeSettings.EnableEta2Test) defs.Add(Loc.T("StepEfficiency2", "Efficiency 2 Test"));
        if (RuntimeSettings.EnableEta3Test) defs.Add(Loc.T("StepEfficiency3", "Efficiency 3 Test"));
        if (RuntimeSettings.EnableVacTest) defs.Add(Loc.T("StepVacuum", "Vacuum Test"));

        if (defs.Count == 0)
        {
            WorkflowSteps.Clear();
            return;
        }

        var next = new List<WorkflowStepItem>(defs.Count);
        for (int i = 0; i < defs.Count; i++)
        {
            int num = i + 1;
            string state;
            if (phase == TestPhase.Failed)
            {
                state = num < activeStepIndex ? "Done" : num == activeStepIndex ? "Failed" : "Pending";
            }
            else if (phase == TestPhase.Completed || overallStatus != JudgementStatus.NotTested && activeStepIndex >= defs.Count && !IsTesting)
            {
                state = overallStatus == JudgementStatus.Ng && num == activeStepIndex ? "Failed" : "Done";
            }
            else if (IsTesting && activeStepIndex > 0)
            {
                state = num < activeStepIndex ? "Done" : num == activeStepIndex ? "Active" : "Pending";
            }
            else
            {
                state = "Pending";
            }

            next.Add(new WorkflowStepItem(num, defs[i], state));
        }

        if (WorkflowSteps.Count == next.Count)
        {
            bool identical = true;
            for (int i = 0; i < next.Count; i++)
            {
                if (WorkflowSteps[i] != next[i]) { identical = false; break; }
            }
            if (identical) return;
        }

        WorkflowSteps.Clear();
        foreach (var item in next)
            WorkflowSteps.Add(item);
    }

    /// <summary>步骤进度文案：第几步/共几步 + 当前步骤剩余秒数。</summary>
    private static string BuildProgressText(TestSnapshot snap)
    {
        if (snap.TotalSteps <= 0 || snap.StepIndex <= 0) return string.Empty;

        string label = Loc.F("ProgressStep", "Step {0}/{1}", snap.StepIndex, snap.TotalSteps);
        return snap.StepRemainingSeconds > 0
            ? Loc.F("ProgressWithRemaining", "{0} · {1}s left", label, snap.StepRemainingSeconds)
            : label;
    }

    /// <summary>
    /// 汇总所有超差项：项目名 + 实测值 + 上下限 + 超差方向，让操作工无需逐行比对即可定位 NG 原因。
    /// 判定依据是 MeasuredField.Status，与总判定同源，不重复计算。
    /// </summary>
    private string BuildNgReasonText(TestSnapshot snap)
    {
        if (snap.OverallStatus != JudgementStatus.Ng) return string.Empty;

        var sb = new StringBuilder();
        AppendNg(sb, snap.OpenFlow, "LblBlastAirVolume", "Blast air volume", QLo, QUp);
        AppendNg(sb, snap.OpenPower, "LblInputPower", "Input power", PLo, PUp);
        AppendNg(sb, snap.OpenCurrent, "LblOpenCurrent", "Open current", ILo, IUp);
        AppendNg(sb, snap.InletPower, "LblInletPower", "Inlet power", P2Lo, P2Hi);
        AppendNg(sb, snap.InletEfficiency, "LblInletEfficiency", "Inlet efficiency", EtaLo, EtaHi);
        AppendNg(sb, snap.MaxVacuum, "LblMaxVacuum", "Max vacuum", VacLo, VacUp);
        return sb.ToString();
    }

    private static void AppendNg(StringBuilder sb, MeasuredField field, string key, string fallback, string lo, string hi)
    {
        if (field.Status != JudgementStatus.Ng) return;
        if (sb.Length > 0) sb.Append('\n');

        string name = Loc.T(key, fallback);
        double value = field.RawValue;
        string direction = double.TryParse(hi, NumberStyles.Any, CultureInfo.CurrentCulture, out double hiVal) && value > hiVal
            ? Loc.T("NgAboveLimit", "↑ above")
            : double.TryParse(lo, NumberStyles.Any, CultureInfo.CurrentCulture, out double loVal) && value < loVal
                ? Loc.T("NgBelowLimit", "↓ below")
                : string.Empty;

        sb.Append(Loc.F("NgReasonLine", "{0} {1}: {2} ({3}~{4})", name, direction, field.DisplayValue, lo, hi));
    }

    private async Task OnTestCompletedAsync(TestRecord record)
    {
        try
        {
            await _repo.SaveShiftUseSnAsync(UseBarcode, SerialNumber);

            if (IsMockMode)
            {
                // Mock 模式绝不写测试记录与产量统计：
                // 否则产线忘记关模拟，操作工点一下就能「测」出 OK/NG 并污染真实数据与良率。
                Log.Warning("Mock mode active: TestRecord {RecId} NOT persisted (result={Result})", record.RecId, record.TestValue);
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    LastBarcode = record.Sn;
                    BarcodeInput = string.Empty;
                    StepMessage = Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved");
                    // 模拟台架测试完成后自动断电归位，方便下一次演示
                    _hw.MockState.CleanerPoweredOn = false;
                    IsMockPoweredOn = false;
                    UiNotifier.Info(Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved"));
                });
                return;
            }

            var stats = await _repo.RecordTestResultAndUpdateStatsAsync(record);
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ApplyStats(stats);
                LastBarcode = record.Sn;
                BarcodeInput = string.Empty;
                StepMessage = Loc.T("MsgDataSaveOk", "Data Save OK");
                UiNotifier.Success($"{record.Sn} · {record.TestValue}");
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to persist TestRecord {RecId} (barcode {Barcode})", record.RecId, record.Sn);
            Application.Current?.Dispatcher.Invoke(() =>
            {
                // 保存故障独立于实时流程提示，后续测试成功也不能掩盖之前未保存的记录。
                RecordSaveError = Loc.F(
                    "MsgRecordSaveFailed",
                    "Last unsaved record: {0} | Barcode: {1} | Measurement: {2}. Save failed. Contact an administrator and check the logs.",
                    record.RecId, record.Sn, record.TestValue);
                StepMessage = Loc.T("MsgDataSaveFail", "Data Save Fail");
            });
        }
    }

    [RelayCommand]
    private async Task ResetStatsAsync()
    {
        // 清零整班产量不可撤销：必须由视图层完成二次确认 + 管理员密码校验。
        // 未注入处理器时（如单测）保持原行为，不阻断自动化流程。
        if (ConfirmResetHandler != null && !await ConfirmResetHandler())
            return;

        var stats = await _repo.ResetShiftStatisticsAsync();
        ApplyStats(stats);
    }

    public Task SaveSerialNumberAsync()
        => _repo.SaveShiftUseSnAsync(UseBarcode, SerialNumber);

    [RelayCommand]
    private void ToggleMockPower()
    {
        if (!IsMockMode) return;
        _hw.MockState.CleanerPoweredOn = !_hw.MockState.CleanerPoweredOn;
        IsMockPoweredOn = _hw.MockState.CleanerPoweredOn;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        App.ApplyTheme(IsDarkTheme);
        UiNotifier.Info(Loc.T(IsDarkTheme ? "MsgThemeDark" : "MsgThemeLight", IsDarkTheme ? "Switched to Dark Console theme." : "Switched to Light theme."));
    }

    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        string nextLang = RuntimeSettings.Language == "zh-CN" ? "en-US" : "zh-CN";
        RuntimeSettings.Language = nextLang;
        await _repo.SaveRuntimeSettingsAsync(RuntimeSettings);
        App.ApplyLanguage(nextLang);
        CurrentLanguageLabel = nextLang == "zh-CN" ? "中" : "EN";
        RefreshWorkflowSteps(StepIndex, _engine.CurrentSnapshot.Phase, OverallStatus);
        UpdateHardwareConnectionStatus();
        UiNotifier.Info(Loc.T("MsgLanguageSwitched", nextLang == "zh-CN" ? "已切换为中文界面" : "Switched to English"));
    }
}
