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
    SystemSettings,
    DeviceOps,
    Quality,
    UsersAudit
}

public sealed record WorkflowStepItem(int Number, string Title, string State);

public enum ResultSaveState
{
    None,
    Pending,
    Saved,
    Failed,
    Mock
}

public partial class MainViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly HardwareManager _hw;
    private readonly TestEngine _engine;
    private readonly SessionService? _session;
    private readonly AuditLogger? _audit;
    private readonly TestResultCoordinator _results;
    private readonly TestRuntimeCoordinator _runtime;
    private readonly SemaphoreSlim _pendingReplayGate = new(1, 1);
    private readonly object _backgroundTaskGate = new();
    private readonly HashSet<Task> _backgroundTasks = new();
    private string _completionStepMessage = string.Empty;

    public AppRuntimeSettings RuntimeSettings { get; private set; } = new();
    public VacuumModelSetting ActiveModel { get; private set; } = new();
    private CalibrationProfile _amend3a = new();
    private CalibrationProfile _amend3b = new();

    [ObservableProperty] private string _temperatureText = "20.0";
    [ObservableProperty] private string _humidityText = "60.0";
    [ObservableProperty] private string _pressureText = "101.3";
    [ObservableProperty] private string _modelNameText = "C3003-B3";
    [ObservableProperty] private string _testTimeText = "0";
    [ObservableProperty] private string _flowUnitText = "L/s";
    [ObservableProperty] private string _vacuumUnitText = "kPa";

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallVerdictText))]
    private string _overallDisplay = "—";

    private DateTimeOffset? _lastMeterUpdatedAt;
    private TestPhase _lastSnapshotPhase = TestPhase.Idle;
    private string? _activeShiftSerialNumber;
    private bool _isUnsafeState;

    private readonly DeviceHealthMonitor? _healthMonitor;
    private readonly PendingTestRecordStore? _pendingStore;

    /// <summary>配方被校验拒绝 → 生产暂停中。为 true 时顶部告警条由配置错误占用。</summary>
    private bool _configurationBlocked;
    private TestConfigurationException? _configurationError;

    /// <summary>当前是否因配方不合规而暂停生产（界面可据此禁用/提示）。</summary>
    public bool IsConfigurationBlocked => _configurationBlocked;

    /// <summary>最近一次被拒绝的配置错误，供诊断与"重试"操作复用。</summary>
    public TestConfigurationException? ConfigurationError => _configurationError;

    /// <summary>
    /// 把当前配置错误翻译成"应该去哪个页面的哪个分区修"。
    /// 为 null 表示这条错误没有可定位的落点（旧抛出点没有 Code），界面上不显示"前往修复"，
    /// 而不是显示一个点了没反应的按钮。
    /// </summary>
    public ConfigErrorTarget? ConfigFixTarget => ConfigErrorTarget.Resolve(_configurationError);

    /// <summary>告警条上"前往修复"按钮是否可用。</summary>
    public bool HasConfigFixTarget => ConfigFixTarget is not null;

    /// <summary>最近一条测试记录：语言切换后据此重算待机摘要文案。</summary>
    private TestRecord? _lastTestRecord;
    /// <summary>最近一次硬件连接错误：启动早期先按默认语言生成告警，语言生效后据此重算。</summary>
    private IReadOnlyList<string> _lastHardwareErrors = Array.Empty<string>();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallVerdictText))]
    private JudgementStatus _overallStatus = JudgementStatus.NotTested;

    /// <summary>待机时不显示破折号，改为“待测”状态文案；硬件安全锁存时明确提示异常。</summary>
    public string OverallVerdictText => _isUnsafeState
        ? Loc.T("TxtVerdictUnsafe", "UNSAFE")
        : OverallStatus == JudgementStatus.NotTested
            ? Loc.T("TxtVerdictPending", "PENDING")
            : OverallDisplay;
    [ObservableProperty] private string _stepMessage = Loc.T("TxtStepWaiting", "Waiting for test…");
    [ObservableProperty] private string _ngReasonText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecordSaveError))]
    private string _recordSaveError = string.Empty;

    public bool HasRecordSaveError => !string.IsNullOrEmpty(RecordSaveError);

    // 测试进度
    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private int _totalSteps;
    [ObservableProperty] private int _stepRemainingSeconds;
    [ObservableProperty] private TestPhase _currentPhase = TestPhase.Idle;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    private double _overallProgress;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private bool _hasProgress;
    /// <summary>待机时总判定卡片展示当前机型启用的测试流程。</summary>
    [ObservableProperty] private string _workflowSummaryText = string.Empty;
    /// <summary>合并后的步骤条直接显示百分比，不再单独占一行进度文案。</summary>
    public string ProgressPercentText => $"{OverallProgress * 100:0}%";
    [ObservableProperty] private ResultSaveState _resultPersistenceStatus = ResultSaveState.None;

    // 待机态测量区：暂无实时测量值时展示上一次测试摘要
    [ObservableProperty] private string _lastTestSummaryText = string.Empty;
    [ObservableProperty] private string _lastTestDetailText = string.Empty;
    [ObservableProperty] private bool _hasLastTest;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowIdleLastTestSummary))]
    private bool _hasLiveMeasurements;
    /// <summary>待机时在测量区顶部显示一条紧凑的上次测试摘要；六项测量行始终保留。</summary>
    public bool ShowIdleLastTestSummary => !IsTesting && !HasLiveMeasurements;

    public bool HasBarcode => !string.IsNullOrWhiteSpace(BarcodeInput);
    public bool ShowBarcodeSection => UseBarcode;
    public bool ShowResultPersistenceStatus => ResultPersistenceStatus != ResultSaveState.None;
    public bool ShowIdleWorkflowGuidance => !IsTesting
        && OverallStatus == JudgementStatus.NotTested
        && CurrentPhase is TestPhase.Idle or TestPhase.WaitingStart;

    public string OperatorActionTone
    {
        get
        {
            if (_configurationBlocked || _isUnsafeState || HasHardwareWarning || CurrentPhase == TestPhase.Failed)
                return "Danger";
            if (IsTesting)
                return "Active";
            if (CurrentPhase == TestPhase.Completed)
            {
                if (OverallStatus == JudgementStatus.Ng || ResultPersistenceStatus is ResultSaveState.Failed or ResultSaveState.Mock)
                    return "Warning";
                return "Success";
            }
            return HasBarcode || !UseBarcode ? "Ready" : "Info";
        }
    }

    /// <summary>
    /// 当前配方是否会由程控电源供电：产品在开测前不带电，不能靠电流自动触发，
    /// 需要操作员按 F9 / 点击开始请求启动。
    /// </summary>
    public bool IsProgrammableSupplyActive
    {
        get
        {
            if (ActiveModel.SupplyMode == SupplyMode.Relay) return false;
            bool available = ActiveModel.PowerSupplyType == PowerSupplyType.Dc
                ? RuntimeSettings.EnablePowerSupply && _hw.PowerSupply.IsConnected
                : RuntimeSettings.EnableAcPowerSource && _hw.AcPowerSource.IsConnected;
            return ActiveModel.SupplyMode == SupplyMode.Programmable || available;
        }
    }

    /// <summary>请求引擎启动一次测试（仅程控供电模式生效）。</summary>
    public void RequestStart() => _engine.RequestStart();

    public string OperatorActionStateText
    {
        get
        {
            if (_configurationBlocked || HasHardwareWarning)
                return Loc.T("ActionStateNotReady", "Not ready");
            if (_isUnsafeState || CurrentPhase == TestPhase.Failed)
                return Loc.T("ActionStateStopped", "Stopped");
            if (IsTesting)
                return Loc.T("ActionStateTesting", "Testing");
            if (CurrentPhase == TestPhase.Completed)
                return OverallStatus == JudgementStatus.Ok
                    ? Loc.T("ActionStateCompleteOk", "Test OK")
                    : Loc.T("ActionStateCompleteNg", "Test NG");
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionStateScan", "Scan barcode");
            if (IsProgrammableSupplyActive)
                return Loc.T("ActionStateReadyStart", "Ready to start");
            return Loc.T("ActionStatePowerOn", "Ready to power on");
        }
    }

    public string OperatorActionTitle
    {
        get
        {
            if (_configurationBlocked)
                return Loc.T("ActionTitleBlocked", "Production paused");
            if (_isUnsafeState)
                return Loc.T("ActionTitleUnsafe", "Keep the test bench powered off");
            if (HasHardwareWarning)
                return Loc.T("ActionTitleHardware", "Check the connected equipment");
            if (IsTesting || CurrentPhase == TestPhase.Failed)
                return StepMessage;
            if (CurrentPhase == TestPhase.Completed)
            {
                if (OverallStatus == JudgementStatus.Ok)
                    return Loc.T("ActionTitleResultOk", "Test passed");
                if (OverallStatus == JudgementStatus.Ng)
                    return Loc.T("ActionTitleResultNg", "Test did not pass");
            }
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionTitleScan", "Scan the product barcode");
            if (IsProgrammableSupplyActive)
                return Loc.T("ActionTitleStart", "Start the test (F9)");
            return Loc.T("ActionTitlePowerOn", "Power on the product");
        }
    }

    public string OperatorActionDetail
    {
        get
        {
            if (_configurationBlocked || _isUnsafeState || HasHardwareWarning)
                return string.IsNullOrWhiteSpace(HardwareWarning)
                    ? StepMessage
                    : HardwareWarning;
            if (CurrentPhase == TestPhase.Failed)
                return Loc.T("ActionDetailFailed", "Confirm the product is powered off, resolve the issue, then continue.");
            if (IsTesting)
            {
                if (StepIndex <= 0)
                    return Loc.T("ActionDetailStarting", "Preparing the test bench. Keep the unit and connections unchanged.");
                return StepRemainingSeconds > 0
                    ? Loc.F("ActionDetailTestingRemaining",
                        "Step {0} of {1} · about {2}s remaining. Keep the unit and connections unchanged.",
                        StepIndex, TotalSteps, StepRemainingSeconds)
                    : Loc.F("ActionDetailTesting",
                        "Step {0} of {1}. Keep the unit and connections unchanged.",
                        StepIndex, TotalSteps);
            }
            if (CurrentPhase == TestPhase.Completed)
            {
                if (ResultPersistenceStatus == ResultSaveState.Failed)
                    return Loc.T("ActionDetailSaveFailed",
                        "Measurement is complete, but the record is not saved yet. Review the persistent warning below.");
                if (IsWaitingPowerOff)
                    return Loc.F("ActionDetailWaitingPowerOff",
                        "Live current {0} A detected — power off the unit before starting the next test.",
                        RtCurrent);
                if (ResultPersistenceStatus == ResultSaveState.Mock)
                    return Loc.T("ActionDetailMockResult", "This is a mock result and was not written to production records.");
                if (ResultPersistenceStatus == ResultSaveState.Pending)
                    return Loc.T("ActionDetailSaving", "The measurement is complete. Saving the result...");
                return Loc.T("ActionDetailComplete",
                    "The result was saved. Power off the unit, then prepare the next product.");
            }
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionDetailScan",
                    "Scan or type the barcode. It will be locked automatically when the test starts.");
            if (UseBarcode)
                return IsProgrammableSupplyActive
                    ? Loc.F("ActionDetailProgrammableStartBarcode",
                        "Barcode {0} is ready. Press F9 to start; the programmable supply will apply the rated voltage/frequency.",
                        BarcodeInput.Trim())
                    : Loc.F("ActionDetailBarcodeReady",
                        "Barcode {0} is ready. Power on the unit to start automatically; do not scan another product.",
                        BarcodeInput.Trim());
            return IsProgrammableSupplyActive
                ? Loc.T("ActionDetailProgrammableStart",
                    "Programmable supply mode: press F9 to start; the system applies the rated voltage/frequency and powers the unit.")
                : Loc.T("ActionDetailNoBarcode",
                    "This recipe does not require a barcode. Power on the unit to start automatically.");
        }
    }

    public string OperatorActionProgressText
    {
        get
        {
            if (IsTesting)
                return string.IsNullOrWhiteSpace(ProgressText)
                    ? ProgressPercentText
                    : $"{ProgressText} · {ProgressPercentText}";
            if (CurrentPhase == TestPhase.Completed)
            {
                if (IsWaitingPowerOff && ResultPersistenceStatus != ResultSaveState.Failed)
                    return Loc.F("ActionMetricWaitingPowerOff", "Waiting power off · {0} A", RtCurrent);
                return ResultPersistenceText;
            }
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionMetricWaitingBarcode", "Barcode not scanned");
            if (UseBarcode)
                return Loc.T("ActionMetricBarcodeReady", "Barcode ready");
            if (IsProgrammableSupplyActive)
                return Loc.T("ActionMetricReadyStart", "Waiting for start (F9)");
            return Loc.T("ActionMetricWaitingPower", "Waiting for power");
        }
    }

    public string BarcodeStatusText
    {
        get
        {
            if (IsTesting)
                return Loc.T("TxtBarcodeLocked", "Locked for this test");
            if (IsBarcodeConfirmed && HasBarcode)
                return Loc.T("TxtBarcodeConfirmed", "Confirmed · power on");
            if (HasBarcode)
                return Loc.T("TxtBarcodeReady", "Barcode ready");
            return Loc.T("TxtScannerStandby", "Ready to scan");
        }
    }

    public string ResultPersistenceText => ResultPersistenceStatus switch
    {
        ResultSaveState.Pending => Loc.T("ResultSavePending", "Saving result"),
        ResultSaveState.Saved => Loc.T("ResultSaveSaved", "Result saved"),
        ResultSaveState.Failed => Loc.T("ResultSaveFailed", "Result not saved"),
        ResultSaveState.Mock => Loc.T("ResultSaveMock", "Mock result not saved"),
        _ => string.Empty
    };

    // 产量统计 & 条码
    [ObservableProperty] private string _serialNumber = "0";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestStats))]
    private string _totalNum = "0";
    [ObservableProperty] private string _okNum = "0";
    [ObservableProperty] private string _ngNum = "0";
    [ObservableProperty] private string _okPercent = "0%";
    [ObservableProperty] private string _barcodeInput = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BarcodeStatusText))]
    private bool _isBarcodeConfirmed;
    [ObservableProperty] private string _lastBarcode = string.Empty;
    [ObservableProperty] private bool _useBarcode;
    [ObservableProperty] private bool _isWaitingPowerOff;

    public TestRecord? LastTestRecord => _lastTestRecord;
    public bool CanPrintLastLabel => HasLastTest && !IsTesting && HasRolePermission(AppPermission.PrintReport);
    public bool CanViewLastDetail => HasLastTest && !IsTesting && HasRolePermission(AppPermission.ViewHistory);

    /// <summary>尚无产量时用「— / 待测试」代替 0%，避免被误读为真实良率。</summary>
    public bool HasTestStats => int.TryParse(TotalNum, out var n) && n > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchPage))]
    [NotifyPropertyChangedFor(nameof(CanResetStats))]
    [NotifyPropertyChangedFor(nameof(ShowIdleLastTestSummary))]
    [NotifyPropertyChangedFor(nameof(CanPrintLastLabel))]
    [NotifyPropertyChangedFor(nameof(CanViewLastDetail))]
    [NotifyPropertyChangedFor(nameof(CanStartTraining))]
    [NotifyPropertyChangedFor(nameof(CanExitTraining))]
    private bool _isTesting;
    public bool CanSwitchPage => !IsTesting;
    public bool CanResetStats => !IsTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTestBenchPage))]
    [NotifyPropertyChangedFor(nameof(IsHistoryPage))]
    [NotifyPropertyChangedFor(nameof(IsModelSettingsPage))]
    [NotifyPropertyChangedFor(nameof(IsCalibrationDebugPage))]
    [NotifyPropertyChangedFor(nameof(IsSystemSettingsPage))]
    [NotifyPropertyChangedFor(nameof(IsDeviceOpsPage))]
    [NotifyPropertyChangedFor(nameof(IsQualityPage))]
    [NotifyPropertyChangedFor(nameof(IsUsersAuditPage))]
    private WorkbenchPage _currentPage = WorkbenchPage.TestBench;

    public bool IsTestBenchPage => CurrentPage == WorkbenchPage.TestBench;
    public bool IsHistoryPage => CurrentPage == WorkbenchPage.History;
    public bool IsModelSettingsPage => CurrentPage == WorkbenchPage.ModelSettings;
    public bool IsCalibrationDebugPage => CurrentPage == WorkbenchPage.CalibrationDebug;
    public bool IsSystemSettingsPage => CurrentPage == WorkbenchPage.SystemSettings;
    public bool IsDeviceOpsPage => CurrentPage == WorkbenchPage.DeviceOps;
    public bool IsQualityPage => CurrentPage == WorkbenchPage.Quality;
    public bool IsUsersAuditPage => CurrentPage == WorkbenchPage.UsersAudit;

    public bool CanAccessTestBenchPage => true;
    public bool CanAccessHistoryPage => HasRolePermission(AppPermission.ViewHistory);
    public bool CanAccessModelSettingsPage => HasRolePermission(AppPermission.RunTest) || HasRolePermission(AppPermission.EditModels);
    public bool CanAccessCalibrationDebugPage => HasRolePermission(AppPermission.EditCalibration);
    public bool CanAccessSystemSettingsPage => HasRolePermission(AppPermission.EditSystemSettings);
    public bool CanAccessDeviceOpsPage => HasRolePermission(AppPermission.Maintenance);
    public bool CanAccessQualityPage => HasRolePermission(AppPermission.ViewQuality);
    public bool CanAccessUsersAuditPage => _session == null
        || RolePermissions.HasAny(_session.Role, AppPermission.ManageUsers | AppPermission.ViewAudit);

    public bool ShowResetStatsButton => HasRolePermission(AppPermission.ResetStatistics);

    public bool CanAccessPage(WorkbenchPage page) => page switch
    {
        WorkbenchPage.TestBench => CanAccessTestBenchPage,
        WorkbenchPage.History => CanAccessHistoryPage,
        WorkbenchPage.ModelSettings => CanAccessModelSettingsPage,
        WorkbenchPage.CalibrationDebug => CanAccessCalibrationDebugPage,
        WorkbenchPage.SystemSettings => CanAccessSystemSettingsPage,
        WorkbenchPage.DeviceOps => CanAccessDeviceOpsPage,
        WorkbenchPage.Quality => CanAccessQualityPage,
        WorkbenchPage.UsersAudit => CanAccessUsersAuditPage,
        _ => false
    };

    private bool HasRolePermission(AppPermission permission)
        => _session == null || RolePermissions.Has(_session.Role, permission);

    [ObservableProperty] private bool _isDarkTheme = App.IsDarkTheme;

    /// <summary>当前登录用户与角色，供顶栏用户胶囊显示。</summary>
    public string SessionUserText { get; private set; } = string.Empty;
    public string SessionRoleText { get; private set; } = string.Empty;
    public bool IsSessionLocked { get; private set; }

    /// <summary>管理员权限是否已生效（由会话推导，兼容既有绑定）。</summary>
    [ObservableProperty] private bool _isAdminUnlocked;
    [ObservableProperty] private string _currentLanguageLabel = "EN";
    [ObservableProperty] private bool _isOnboardingVisible;

    public UserRole CurrentRole => _session?.Role ?? UserRole.Administrator;

    public ObservableCollection<VacuumModelSetting> QuickSwitchModels { get; } = new();
    public ObservableCollection<WorkflowStepItem> WorkflowSteps { get; } = new();
    public ObservableCollection<WaveformSample> WaveformSamples { get; } = new();
    private const int MaxWaveformPoints = 50;

    [ObservableProperty] private bool _isMockMode = true;
    [ObservableProperty] private bool _isMockPoweredOn;
    [ObservableProperty] private string _hardwareWarning = string.Empty;
    [ObservableProperty] private string _hardwareWarningDetail = string.Empty;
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

    public MainViewModel(
        OnlineTestRepository repo,
        HardwareManager hw,
        TestEngine engine,
        LabelPrintService? labelPrinter = null,
        DeviceHealthMonitor? healthMonitor = null,
        SessionService? session = null,
        AuditLogger? audit = null,
        PendingTestRecordStore? pendingStore = null,
        QualityAlertService? alertService = null,
        TestRuntimeCoordinator? runtime = null,
        TestResultCoordinator? results = null)
    {
        _repo = repo;
        _hw = hw;
        _engine = engine;
        _session = session;
        _audit = audit;
        _runtime = runtime ?? new TestRuntimeCoordinator(repo, hw, engine, healthMonitor);
        _results = results ?? new TestResultCoordinator(repo, pendingStore, labelPrinter, alertService);

        // 就绪灯只读既有状态，所以这里只留引用，不上报、不新增轮询。
        _healthMonitor = healthMonitor;
        _pendingStore = pendingStore;

        if (_healthMonitor != null)
            _healthMonitor.HealthChanged += OnDeviceHealthChanged;

        if (_session != null)
        {
            _session.Changed += RefreshSessionInfo;
            RefreshSessionInfo();
        }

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

        // 配方不合规不再让整个应用起不来（以前会一路抛到 App.Startup 的 catch-all → Shutdown(-1)，
        // 现场除了改数据库没有任何自救手段）。降级为：界面照常打开、顶部告警条说明原因、
        // 监控不启动（因此也不会自动开测），操作员去配方页改好保存即可自动恢复。
        // 启动时补存队列可能非空：先取一次，就绪灯的第一帧才是对的
        RefreshPendingCount();

        bool configured = await TryReloadConfigurationAsync();

        // 上次运行期间数据库写不进去的测试记录在这里补存；失败则保留队列，等下次启动/保存再试。
        report?.Invoke(Loc.T("SplashRetryingPending", "Retrying unsaved test results..."), 0.45);
        await ReplayPendingRecordsAsync();

        if (configured)
        {
            report?.Invoke(Loc.T("SplashConnectHardware", "Connecting hardware..."), 0.65);
            var errors = await _runtime.StartAsync(
                new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _amend3a, _amend3b));
            UpdateHardwareWarning(errors);
        }

        IsLiveElectricAvailable = null;
        LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
        report?.Invoke(Loc.T("SplashReady", "Ready"), 1.0);
    }

    public async Task ReloadConfigurationAsync()
    {
        var configuration = await _runtime.LoadConfigurationAsync();
        RuntimeSettings = configuration.Settings;

        // 演练期间在内存里强制 Mock：不写库，退出演练时重新读库就恢复真实设置。
        // 只改界面标志是不够的——硬件是否真的走 Mock 由 HardwareManager 按这份设置决定。
        if (Training.IsActive && !RuntimeSettings.UseMockHardware)
        {
            RuntimeSettings.UseMockHardware = true;
            Log.Warning("Training session: UseMockHardware forced on for this process only");
        }
        ActiveModel = configuration.Model;
        _amend3a = configuration.Amend3a;
        _amend3b = configuration.Amend3b;

        ApplyModelToUi();

        var stats = await _repo.GetShiftStatisticsAsync();
        var (recent, _) = await _repo.QueryRecordsPagedAsync(HistoryQueryType.All, null, null, null, 1);
        RefreshWorkflowSteps(0, TestPhase.Idle, JudgementStatus.NotTested);
        ApplyStats(stats);
        UpdateLastTestFromRecord(recent.FirstOrDefault());
    }

    /// <summary>
    /// 重载运行时配置，但**不把异常抛给界面**：配方被校验拒绝时降级为
    /// 「顶部告警条 + 暂停生产」，并返回 false。
    /// 返回 true 表示配置已生效（含从阻断状态恢复后自动重启监控）。
    /// </summary>
    public async Task<bool> TryReloadConfigurationAsync()
    {
        bool wasBlocked = _configurationBlocked;
        try
        {
            await ReloadConfigurationAsync();
        }
        catch (TestConfigurationException ex)
        {
            await BlockOnConfigurationAsync(ex);
            return false;
        }

        _configurationBlocked = false;
        _configurationError = null;
        OnPropertyChanged(nameof(IsConfigurationBlocked));
        NotifyConfigFixTargetChanged();
        NotifyOperatorStateChanged();

        // 之前就是因为配置不合规被暂停的，现在配置修好了：把监控接回去。
        // （普通的 PauseMonitoringAsync 不动这个标志，所以不会被这里误唤醒。）
        if (wasBlocked && _runtime.IsPaused)
        {
            var errors = await _runtime.StartAsync(
                new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _amend3a, _amend3b));
            IsLiveElectricAvailable = null;
            LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
            UpdateHardwareWarning(errors);
        }

        return true;
    }

    /// <summary>配方被校验拒绝：暂停生产、把配方读出来展示、顶部给出可行动的原因。</summary>
    private async Task BlockOnConfigurationAsync(TestConfigurationException ex)
    {
        _configurationBlocked = true;
        _configurationError = ex;
        Log.Error(ex, "Runtime configuration was rejected; production is blocked");

        // 尽力把当前配方读出来展示（不校验、不喂引擎），否则界面全是空字段，操作员无从下手。
        try
        {
            var display = await _runtime.LoadConfigurationForDisplayAsync();
            RuntimeSettings = display.Settings;
            ActiveModel = display.Model;
            _amend3a = display.Amend3a;
            _amend3b = display.Amend3b;
            ApplyModelToUi();
        }
        catch (Exception displayEx)
        {
            Log.Warning(displayEx, "Failed to load the rejected configuration for display");
        }

        // 引擎绝不能继续用旧口径跑生产：配置既然不一致，先把监控停掉。
        if (!_runtime.IsPaused)
        {
            try
            {
                await _runtime.PauseAsync();
            }
            catch (HardwareSafetyException hw)
            {
                Log.Error(hw, "Pausing after a rejected configuration left the outputs unsafe");
            }
        }

        HasHardwareWarning = true;
        HardwareWarning = Loc.T(
            "MsgConfigBlockedSummary",
            "Production is paused: the active recipe does not pass configuration checks.");
        HardwareWarningDetail = ConfigErrorText.Describe(ex);
        OnPropertyChanged(nameof(IsConfigurationBlocked));
        NotifyConfigFixTargetChanged();
        NotifyOperatorStateChanged();
        RefreshReadiness();
    }

    /// <summary>配置错误变了，"前往修复"的可用性与目标一起变；三者必须同一次通知，否则按钮和提示会错位。</summary>
    private void NotifyConfigFixTargetChanged()
    {
        OnPropertyChanged(nameof(ConfigFixTarget));
        OnPropertyChanged(nameof(HasConfigFixTarget));
    }

    /// <summary>把当前配方映射到测量区展示字段（纯赋值，不碰引擎、不查库）。</summary>
    private void ApplyModelToUi()
    {
        IsMockMode = RuntimeSettings.UseMockHardware;
        IsMockPoweredOn = _hw.MockState.CleanerPoweredOn;
        ModelNameText = ActiveModel.ModelName;
        FlowUnitText = FlowUnitConverter.Label(ActiveModel.FlowUnit);
        VacuumUnitText = ActiveModel.VacuumUnitLabel;

        // 配方一换，就绪灯里的"当前机种/条码/自动打印"三项都要跟着变
        RefreshReadiness();

        // v3：六组限值随步骤独立，测量区每行显示「产生该值的那一步」的上下限，
        // 否则操作工会拿全开的风量限值去对照效率 2 的读数。
        var openLimit = ActiveModel.GetStepLimit(TestSteps.Open);
        var vacLimit = ActiveModel.GetStepLimit(TestSteps.Vac);

        QUp = openLimit.QHi.ToString("0.##");
        QLo = openLimit.QLo.ToString("0.##");
        PUp = openLimit.PowerHi.ToString("0.##");
        PLo = openLimit.PowerLo.ToString("0.##");
        IUp = openLimit.CurHi.ToString("0.##");
        ILo = openLimit.CurLo.ToString("0.##");
        ApplyInletLimits(ActiveModel.GetStepLimit(TestSteps.Eta1));
        VacUp = vacLimit.VacHi.ToString("0.##");
        VacLo = vacLimit.VacLo.ToString("0.##");
        CurrentLanguageLabel = LanguageLabel(RuntimeSettings.Language);
        IsDarkTheme = App.IsDarkTheme;
        NotifyOperatorStateChanged();
    }

    /// <summary>
    /// 吸入功率 / 吸入效率的上下限跟随「产生当前显示值的那一档」。
    /// 三档限值不同，用固定一档对照会让操作工误判。
    /// </summary>
    private void ApplyInletLimits(ModelStepLimit limit)
    {
        P2Hi = limit.P2Hi.ToString("0.##");
        P2Lo = limit.P2Lo.ToString("0.##");
        EtaHi = limit.EfficHi.ToString("0.##");
        EtaLo = limit.EfficLo.ToString("0.##");
    }

    /// <summary>把最近一条测试记录格式化为待机摘要，让空着的测量区也有信息价值。</summary>
    private void UpdateLastTestFromRecord(TestRecord? record)
    {
        _lastTestRecord = record;
        if (record == null)
        {
            HasLastTest = false;
            LastTestSummaryText = string.Empty;
            LastTestDetailText = string.Empty;
        }
        else
        {
            HasLastTest = true;
            LastTestSummaryText = Loc.F("TxtLastTestSummary", "上次：{0} · {1} · {2:MM-dd HH:mm}",
                record.Sn, record.TestValue, record.AddTime);
            LastTestDetailText = Loc.F("TxtLastTestDetail", "风量 {0:0.00} {1} · 功率 {2:0.00} W · 真空 {3:0.00} kPa",
                record.TestQ, record.Unit, record.TestOpenPower, record.TestVacuum);
        }

        OnPropertyChanged(nameof(LastTestRecord));
        OnPropertyChanged(nameof(CanPrintLastLabel));
        OnPropertyChanged(nameof(CanViewLastDetail));
    }

    public async Task PauseMonitoringAsync()
    {
        await _runtime.PauseAsync();
    }

    public async Task ResumeMonitoringAsync()
    {
        // 恢复也必须走降级路径：配方还是不合规就不该把监控接回去。
        if (!await TryReloadConfigurationAsync()) return;

        var errors = await _runtime.StartAsync(
            new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _amend3a, _amend3b));
        IsLiveElectricAvailable = null;
        LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateHardwareWarning(errors);
    }

    private void UpdateHardwareWarning(IReadOnlyList<string> errors)
    {
        _lastHardwareErrors = errors.ToArray();

        // 配置被拒期间，告警条必须留给配置错误（那才是操作员要处理的事）；
        // 恢复后再把硬件状态显示回来。
        if (_configurationBlocked)
        {
            RefreshReadiness();
            return;
        }

        if (errors.Count == 0)
        {
            HasHardwareWarning = false;
            HardwareWarning = string.Empty;
            HardwareWarningDetail = string.Empty;
        }
        else
        {
            HasHardwareWarning = true;

            // 半层的异常串（"4I4D(COM1): Access to the path 'COM1' is denied."）只适合放日志/悬浮提示，
            // 顶部告警条给操作员一句能行动的话：哪几个口、可能什么原因、下一步做什么。
            var devices = new List<string>();
            foreach (var error in errors)
            {
                int colon = error.IndexOf(':');
                string name = (colon > 0 ? error[..colon] : error).Trim();
                if (name.Length > 0 && !devices.Contains(name)) devices.Add(name);
            }

            HardwareWarning = Loc.F(
                "MsgHardwareOfflineSummary",
                "{0} serial device(s) unavailable: {1}. Check the cable/driver, or close whatever is holding the port.",
                devices.Count,
                string.Join(", ", devices));

            HardwareWarningDetail = Loc.T("MsgHardwareOfflinePrefix", "Serial offline: ") + string.Join(" | ", errors);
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
            (Loc.T("DevIo", "IO board (4I4D)"), _hw.IO.IsConnected, true),
            (Loc.T("DevPressure", "Vacuum gauge (218A)"), _hw.Pressure.IsConnected, true),
            (Loc.T("DevElectric", "Power meter (871XC)"), _hw.Electric.IsConnected, true),
            (Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"), _hw.TempHumi.IsConnected, RuntimeSettings.EnableTempHumiSensor),
            (Loc.T("DevPowerSupply", "DC power supply (PSU)"), _hw.PowerSupply.IsConnected, RuntimeSettings.EnablePowerSupply),
            (Loc.T("DevAcPowerSource", "AC power source (PA63000)"), _hw.AcPowerSource.IsConnected, RuntimeSettings.EnableAcPowerSource)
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
        OkPercent = stats.TotalNum > 0 ? $"{stats.OkPercent}%" : "—";
        // 条码开关已随配方走：同一工位切机型可各自决定是否扫条码。
        UseBarcode = ActiveModel.UseBarcode;
    }
}
