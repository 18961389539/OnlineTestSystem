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

    /// <summary>配方被校验拒绝 → 生产暂停中。为 true 时顶部告警条由配置错误占用。</summary>
    private bool _configurationBlocked;
    private TestConfigurationException? _configurationError;

    /// <summary>当前是否因配方不合规而暂停生产（界面可据此禁用/提示）。</summary>
    public bool IsConfigurationBlocked => _configurationBlocked;

    /// <summary>最近一次被拒绝的配置错误，供诊断与"重试"操作复用。</summary>
    public TestConfigurationException? ConfigurationError => _configurationError;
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
                return Loc.F("ActionDetailBarcodeReady",
                    "Barcode {0} is ready. Power on the unit to start automatically; do not scan another product.",
                    BarcodeInput.Trim());
            return Loc.T("ActionDetailNoBarcode",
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
        bool configured = await TryReloadConfigurationAsync();

        // 上次运行期间数据库写不进去的测试记录在这里补存；失败则保留队列，等下次启动/保存再试。
        report?.Invoke(Loc.T("SplashRetryPending", "Retrying unsaved test results..."), 0.45);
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
        NotifyOperatorStateChanged();
    }

    /// <summary>把当前配方映射到测量区展示字段（纯赋值，不碰引擎、不查库）。</summary>
    private void ApplyModelToUi()
    {
        IsMockMode = RuntimeSettings.UseMockHardware;
        IsMockPoweredOn = _hw.MockState.CleanerPoweredOn;
        ModelNameText = ActiveModel.ModelName;
        FlowUnitText = ActiveModel.UnitIsLiterPerSec ? "L/s" : "m³/min";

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
        if (_configurationBlocked) return;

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
            (Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"), _hw.TempHumi.IsConnected, RuntimeSettings.EnableTempHumiSensor)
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

    private void OnSnapshotUpdated(TestSnapshot snap)
    {
        bool justStarted = snap.Phase == TestPhase.StartingStep && _lastSnapshotPhase != TestPhase.StartingStep;
        if (justStarted)
            _activeShiftSerialNumber = SerialNumber;
        bool justCompleted = snap.Phase == TestPhase.Completed && _lastSnapshotPhase != TestPhase.Completed;
        _lastSnapshotPhase = snap.Phase;
        if (justCompleted)
            App.PlayResultSound(snap.OverallStatus == JudgementStatus.Ok);

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            CurrentPhase = snap.Phase;
            if (justStarted)
                ResultPersistenceStatus = ResultSaveState.None;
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
                _lastMeterUpdatedAt = updatedAt;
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
            if (!string.IsNullOrEmpty(snap.InletLimitStep))
                ApplyInletLimits(ActiveModel.GetStepLimit(snap.InletLimitStep));
            HasLiveMeasurements = snap.OpenFlow.Status != JudgementStatus.NotTested
                || snap.OpenPower.Status != JudgementStatus.NotTested
                || snap.OpenCurrent.Status != JudgementStatus.NotTested
                || snap.InletPower.Status != JudgementStatus.NotTested
                || snap.InletEfficiency.Status != JudgementStatus.NotTested
                || snap.MaxVacuum.Status != JudgementStatus.NotTested;

            OverallDisplay = snap.OverallDisplay;
            OverallStatus = snap.OverallStatus;
            bool wasUnsafe = _isUnsafeState;
            _isUnsafeState = snap.Phase == TestPhase.Unsafe;
            if (wasUnsafe != _isUnsafeState)
            {
                OnPropertyChanged(nameof(OverallVerdictText));
                NotifyOperatorStateChanged();
            }
            if (_isUnsafeState)
            {
                HasHardwareWarning = true;
                HardwareWarning = snap.StepMessage;
                HardwareWarningDetail = snap.StepMessage;
            }
            else if (wasUnsafe)
            {
                UpdateHardwareWarning(_lastHardwareErrors);
            }
            StepMessage = snap.Phase == TestPhase.Completed && !string.IsNullOrEmpty(_completionStepMessage)
                ? _completionStepMessage
                : snap.StepMessage;
            if (snap.Phase == TestPhase.Completed)
                _completionStepMessage = string.Empty;
            NgReasonText = BuildNgReasonText(snap);
            IsTesting = snap.Phase is TestPhase.StartingStep
                or TestPhase.WaitingStabilize
                or TestPhase.Sampling
                or TestPhase.SwitchingStep
                or TestPhase.Finalizing;
            IsWaitingPowerOff = snap.IsWaitingPowerOff;

            StepIndex = snap.StepIndex;
            TotalSteps = snap.TotalSteps;
            StepRemainingSeconds = snap.StepRemainingSeconds;
            HasProgress = IsTesting && snap.TotalSteps > 0;
            OverallProgress = HasProgress
                ? ((snap.StepIndex - 1) + snap.StepProgress) / snap.TotalSteps
                // 流程已结束：合并后的进度条常驻显示，完成态应显示 100% 而不是回到 0%
                : snap.OverallStatus is JudgementStatus.Ok or JudgementStatus.Ng ? 1 : 0;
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

    /// <summary>语言切换后重算由 C# 拼接的状态文案（顶栏连接状态、流程步骤标题）。</summary>
    public void RefreshLocalizedText(string? language = null)
    {
        // 从系统设置页切换语言时 RuntimeSettings 可能还是旧值，用实际生效的语言回写，
        // 保证顶栏标签和下一次“循环切换”不会跳错。
        if (!string.IsNullOrWhiteSpace(language))
            RuntimeSettings.Language = language;
        CurrentLanguageLabel = LanguageLabel(RuntimeSettings.Language);

        UpdateHardwareWarning(_lastHardwareErrors);
        LastMeterUpdateText = _lastMeterUpdatedAt is DateTimeOffset t
            ? Loc.F("TxtLastMeterUpdate", "Meter updated {0}", t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))
            : Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateLastTestFromRecord(_lastTestRecord);
        _engine.RefreshLocalizedWaitingMessage();
        RefreshWorkflowSteps(StepIndex, _engine.CurrentSnapshot.Phase, OverallStatus);
        OnPropertyChanged(nameof(OverallDisplay));
        OnPropertyChanged(nameof(OverallVerdictText));
        NotifyOperatorStateChanged();
        RefreshSessionInfo();
    }

    partial void OnBarcodeInputChanged(string value)
    {
        IsBarcodeConfirmed = false;
        NotifyOperatorStateChanged();
    }
    partial void OnIsWaitingPowerOffChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnRtCurrentChanged(string value)
    {
        if (IsWaitingPowerOff)
            NotifyOperatorStateChanged();
    }
    partial void OnUseBarcodeChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnIsTestingChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnCurrentPhaseChanged(TestPhase value) => NotifyOperatorStateChanged();
    partial void OnOverallStatusChanged(JudgementStatus value) => NotifyOperatorStateChanged();
    partial void OnStepMessageChanged(string value) => NotifyOperatorStateChanged();
    partial void OnStepIndexChanged(int value) => NotifyOperatorStateChanged();
    partial void OnTotalStepsChanged(int value) => NotifyOperatorStateChanged();
    partial void OnStepRemainingSecondsChanged(int value) => NotifyOperatorStateChanged();
    partial void OnProgressTextChanged(string value) => NotifyOperatorStateChanged();
    partial void OnOverallProgressChanged(double value) => NotifyOperatorStateChanged();
    partial void OnResultPersistenceStatusChanged(ResultSaveState value) => NotifyOperatorStateChanged();
    partial void OnRecordSaveErrorChanged(string value) => NotifyOperatorStateChanged();
    partial void OnHasHardwareWarningChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnHardwareWarningChanged(string value) => NotifyOperatorStateChanged();
    partial void OnIsMockModeChanged(bool value) => NotifyOperatorStateChanged();

    private void NotifyOperatorStateChanged()
    {
        OnPropertyChanged(nameof(HasBarcode));
        OnPropertyChanged(nameof(ShowBarcodeSection));
        OnPropertyChanged(nameof(ShowResultPersistenceStatus));
        OnPropertyChanged(nameof(ShowIdleWorkflowGuidance));
        OnPropertyChanged(nameof(OperatorActionTone));
        OnPropertyChanged(nameof(OperatorActionStateText));
        OnPropertyChanged(nameof(OperatorActionTitle));
        OnPropertyChanged(nameof(OperatorActionDetail));
        OnPropertyChanged(nameof(OperatorActionProgressText));
        OnPropertyChanged(nameof(BarcodeStatusText));
        OnPropertyChanged(nameof(ResultPersistenceText));
    }

    /// <summary>会话变化（登录/切换/锁定）后刷新顶栏用户信息与管理员标记。</summary>
    public void RefreshSessionInfo()
    {
        if (_session == null)
        {
            SessionUserText = Loc.T("RoleOperator", "Operator");
            SessionRoleText = string.Empty;
            IsSessionLocked = false;
            OnPropertyChanged(nameof(SessionUserText));
            OnPropertyChanged(nameof(SessionRoleText));
            OnPropertyChanged(nameof(IsSessionLocked));
            return;
        }

        string roleLabel = RoleLabel(_session.Role);
        string display = _session.IsAuthenticated ? _session.DisplayName : Loc.T("RoleOperator", "Operator");

        // 显示名与角色名相同时（例如播种的 admin）改用账号名，避免顶栏出现「Administrator · Administrator」
        SessionUserText = _session.IsAuthenticated
                          && string.Equals(display, roleLabel, StringComparison.OrdinalIgnoreCase)
            ? _session.UserName
            : display;
        SessionRoleText = roleLabel;
        IsSessionLocked = _session.IsLocked;
        IsAdminUnlocked = _session.Has(AppPermission.EditSystemSettings);

        OnPropertyChanged(nameof(SessionUserText));
        OnPropertyChanged(nameof(SessionRoleText));
        OnPropertyChanged(nameof(IsSessionLocked));
        NotifyRoleVisibilityChanged();
    }

    private void NotifyRoleVisibilityChanged()
    {
        OnPropertyChanged(nameof(CanAccessTestBenchPage));
        OnPropertyChanged(nameof(CanAccessHistoryPage));
        OnPropertyChanged(nameof(CanAccessModelSettingsPage));
        OnPropertyChanged(nameof(CanAccessCalibrationDebugPage));
        OnPropertyChanged(nameof(CanAccessSystemSettingsPage));
        OnPropertyChanged(nameof(CanAccessDeviceOpsPage));
        OnPropertyChanged(nameof(CanAccessQualityPage));
        OnPropertyChanged(nameof(CanAccessUsersAuditPage));
        OnPropertyChanged(nameof(ShowResetStatsButton));
        OnPropertyChanged(nameof(CanPrintLastLabel));
        OnPropertyChanged(nameof(CanViewLastDetail));
    }

    private static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Administrator => Loc.T("RoleAdministrator", "Administrator"),
        UserRole.Inspector => Loc.T("RoleInspector", "Inspector"),
        _ => Loc.T("RoleOperator", "Operator")
    };

    public void RefreshWorkflowSteps(int activeStepIndex, TestPhase phase, JudgementStatus overallStatus)
    {
        // 必须跟引擎同源：引擎按 EffectiveStepOrder 跑，主页面若还按写死的
        // 全开→效率1→效率2→效率3→全堵 显示，自定义顺序时进度会指错步骤。
        var defs = ActiveModel.EffectiveStepOrder
            .Where(ActiveModel.IsStepEnabled)
            .Select(StepDisplayName)
            .ToList();

        WorkflowSummaryText = string.Join("  →  ", defs);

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
            if (phase is TestPhase.Failed or TestPhase.Unsafe)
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
    /// 汇总所有超差项：步骤 + 项目名 + 实测值 + 上下限 + 超差方向。
    /// 数据源是引擎的逐项判定结果，因此「效率 2 的功率超差」这类没有汇总行的项也能列出来。
    /// </summary>
    private string BuildNgReasonText(TestSnapshot snap)
    {
        if (snap.OverallStatus != JudgementStatus.Ng) return string.Empty;

        var sb = new StringBuilder();
        foreach (var j in snap.StepJudgements)
        {
            if (!j.IsNg) continue;
            if (sb.Length > 0) sb.Append('\n');

            string direction = j.Value > j.Hi
                ? Loc.T("NgAboveLimit", "↑ above")
                : j.Value < j.Lo
                    ? Loc.T("NgBelowLimit", "↓ below")
                    : string.Empty;

            sb.Append(Loc.F("NgReasonLine", "{0} {1}: {2} ({3}~{4})",
                $"{StepDisplayName(j.Step)}·{JudgeItemDisplayName(j.ItemKey)}",
                direction,
                j.Value.ToString("0.##"),
                j.Lo.ToString("0.##"),
                j.Hi.ToString("0.##")));
        }
        return sb.ToString();
    }

    private static string StepDisplayName(string step) => step switch
    {
        TestSteps.Open => Loc.T("ChkFullOpenTest", "Full Open Test"),
        TestSteps.Eta1 => Loc.T("ChkEffTest1", "Efficiency Test 1"),
        TestSteps.Eta2 => Loc.T("ChkEffTest2", "Efficiency Test 2"),
        TestSteps.Eta3 => Loc.T("ChkEffTest3", "Efficiency Test 3"),
        _ => Loc.T("ChkFullClosedVac", "Full Closed Vacuum")
    };

    private static string JudgeItemDisplayName(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => Loc.T("LblInputPower", "Input power"),
        JudgeItemKeys.Current => Loc.T("LblOpenCurrent", "Open current"),
        JudgeItemKeys.Flow => Loc.T("LblBlastAirVolume", "Blast air volume"),
        JudgeItemKeys.Vacuum => Loc.T("LblMaxVacuum", "Max vacuum"),
        JudgeItemKeys.InletPower => Loc.T("LblInletPower", "Inlet power"),
        JudgeItemKeys.InletEfficiency => Loc.T("LblInletEfficiency", "Inlet efficiency"),
        _ => itemKey
    };

    private async Task OnTestCompletedAsync(TestRecord record)
    {
        if (IsMockMode)
        {
            // Mock 模式绝不写测试记录与产量统计：
            // 否则产线忘记关模拟，操作工点一下就能「测」出 OK/NG 并污染真实数据与良率。
            Log.Warning("Mock mode active: TestRecord {RecId} NOT persisted (result={Result})", record.RecId, record.TestValue);
            Application.Current?.Dispatcher.Invoke(() =>
            {
                LastBarcode = record.Sn;
                UpdateLastTestFromRecord(record);
                BarcodeInput = string.Empty;
                _completionStepMessage = Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved");
                StepMessage = _completionStepMessage;
                ResultPersistenceStatus = ResultSaveState.Mock;
                // 模拟台架测试完成后自动断电归位，方便下一次演示
                _hw.MockState.CleanerPoweredOn = false;
                IsMockPoweredOn = false;
                UiNotifier.Info(Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved"));
            });
            return;
        }

        Application.Current?.Dispatcher.Invoke(() =>
            ResultPersistenceStatus = ResultSaveState.Pending);
        var outcome = await _results.SaveAsync(record, _activeShiftSerialNumber ?? SerialNumber);
        if (outcome.Persisted && outcome.Statistics != null)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ApplyStats(outcome.Statistics);
                LastBarcode = record.Sn;
                UpdateLastTestFromRecord(record);
                BarcodeInput = string.Empty;
                _completionStepMessage = Loc.T("MsgDataSaveOk", "Data Save OK");
                StepMessage = _completionStepMessage;
                ResultPersistenceStatus = ResultSaveState.Saved;
                UiNotifier.Success($"{record.Sn} · {record.TestValue}");
                TryAutoPrintLabel(record);
            });

            // 本次写成功说明库很可能已恢复：顺手把之前积压的记录补掉。
            TrackBackgroundTask(ReplayPendingRecordsAsync());

            // 主动预警：记录落库后做一次（幂等的）SPC 扫描，发现新的异常就提醒，不阻塞测试流程。
            TrackBackgroundTask(ScanQualityAlertsAsync(record.ModelName));
        }
        else
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                // 保存故障独立于实时流程提示，后续测试成功也不能掩盖之前未保存的记录。
                RecordSaveError = outcome.PendingCount > 0
                    ? Loc.F(
                        "MsgRecordQueued",
                        "Record {0} | Barcode: {1} | Measurement: {2} could not be saved and is queued for retry ({3} pending).",
                        record.RecId, record.Sn, record.TestValue, outcome.PendingCount)
                    : Loc.F(
                        "MsgRecordSaveFailed",
                        "Last unsaved record: {0} | Barcode: {1} | Measurement: {2}. Save failed. Contact an administrator and check the logs.",
                        record.RecId, record.Sn, record.TestValue);
                _completionStepMessage = Loc.T("MsgDataSaveFail", "Data Save Fail");
                StepMessage = _completionStepMessage;
                ResultPersistenceStatus = ResultSaveState.Failed;
            });
        }
    }

    /// <summary>
    /// 测试落库后触发一次主动质量预警扫描（仅覆盖近 7 天与当前机型）。
    /// 扫描是幂等的，只有真正新开/复现的预警才提示，避免每条记录都弹提示。
    /// </summary>
    private async Task ScanQualityAlertsAsync(string? modelName)
    {
        try
        {
            var query = new QualityQuery(
                From: DateTime.Today.AddDays(-6),
                To: DateTime.Today,
                ModelName: string.IsNullOrWhiteSpace(modelName) ? null : modelName,
                LineNum: null,
                GroupBy: QualityGroupBy.Day);

            var result = await _results.ScanQualityAlertsAsync(query);
            if (result == null || !result.HasNew) return;

            var summary = await _results.GetAlertSummaryAsync();
            if (summary == null) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            // 用 InvokeAsync 而不是同步 Invoke：测试完成的后台任务不该被 UI 线程的
            // 一次布局/对话框阻塞住（Invoke 在 UI 忙时会一直等）。
            await dispatcher.InvokeAsync(() =>
            {
                if (summary.OpenCritical > 0)
                    UiNotifier.Warning(Loc.F("QaAlertNewCritical",
                        "Quality alert: {0} new issue(s) detected, {1} critical. Check the Quality page.",
                        result.Created, summary.OpenCritical));
                else
                    UiNotifier.Info(Loc.F("QaAlertNew",
                        "Quality alert: {0} new watch item(s) detected.", result.Created));
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Auto quality alert scan failed");
        }
    }

    /// <summary>确认扫码或输入条码：清理首尾空白并标记为可被下一次扫码直接替换。</summary>
    public bool ConfirmBarcodeInput()
    {
        if (IsTesting) return false;
        string trimmed = BarcodeInput.Trim();
        if (trimmed.Length == 0)
        {
            BarcodeInput = string.Empty;
            IsBarcodeConfirmed = false;
            return false;
        }

        if (!string.Equals(BarcodeInput, trimmed, StringComparison.Ordinal))
            BarcodeInput = trimmed;

        IsBarcodeConfirmed = true;
        return true;
    }

    [RelayCommand]
    private void ClearBarcode()
    {
        if (IsTesting) return;
        BarcodeInput = string.Empty;
        IsBarcodeConfirmed = false;
    }

    [RelayCommand]
    private async Task RetryPendingSaveAsync()
    {
        await ReplayPendingRecordsAsync();
        if (!HasRecordSaveError)
        {
            if (ResultPersistenceStatus == ResultSaveState.Failed)
                ResultPersistenceStatus = ResultSaveState.Saved;
            UiNotifier.Success(Loc.T("MsgPendingSavedSuccess", "Pending test records were saved."));
        }
        else
        {
            UiNotifier.Warning(RecordSaveError);
        }
    }

    /// <summary>补存队列重放。用信号量避免启动补存与测试成功后的补存同时跑。</summary>
    private async Task ReplayPendingRecordsAsync()
    {
        if (!_pendingReplayGate.Wait(0)) return;

        try
        {
            var result = await _results.ReplayAsync();

            if (result.Saved > 0)
            {
                Log.Information("Replayed {Saved} pending test record(s); {Remaining} remaining",
                    result.Saved, result.Remaining);

                var stats = await _repo.GetShiftStatisticsAsync();
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    ApplyStats(stats);
                    if (result.Remaining == 0) RecordSaveError = string.Empty;
                });
            }
            else if (result.Error != null)
            {
                Log.Warning(result.Error, "Pending test record replay failed; {Remaining} record(s) left",
                    result.Remaining);
            }

            if (result.Remaining > 0)
            {
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    RecordSaveError = Loc.F(
                        "MsgRecordQueuePending",
                        "{0} test result(s) are waiting to be saved. They will be retried automatically.",
                        result.Remaining);
                });
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Pending test record replay failed");
        }
        finally
        {
            _pendingReplayGate.Release();
        }
    }

    /// <summary>
    /// 自动打印标签：未配置打印机时静默跳过——产线不能因为没配打印机就在每台产品后弹框。
    /// 打印在独立 STA 线程执行，打印机脱机也不会阻塞下一次测试。
    /// </summary>
    private void TryAutoPrintLabel(TestRecord record)
    {
        // 自动打印与标签尺寸都随配方走：不同机型可以用不同规格的标签。
        if (!ActiveModel.AutoPrintLabel) return;
        if (string.IsNullOrWhiteSpace(RuntimeSettings.LabelPrinterName)) return;

        bool queued = _results.QueueLabel(
            record,
            LabelOptions.From(RuntimeSettings.LabelPrinterName, ActiveModel.LabelWidthMm, ActiveModel.LabelHeightMm),
            error => Log.Warning("Auto label print failed for {RecId}: {Error}", record.RecId, error));
        if (!queued) return;

        if (_audit != null)
            TrackBackgroundTask(_audit.LogAsync(AuditActions.PrintLabel, record.RecId,
                detail: $"{record.Sn} · {record.ModelName} · {record.TestValue}"));
    }

    [RelayCommand]
    private async Task ResetStatsAsync()
    {
        if (IsTesting)
        {
            UiNotifier.Warning(Loc.T("MsgResetBlockedTesting", "测试进行中，无法清零统计。"));
            return;
        }

        // 清零整班产量不可撤销：必须由视图层完成二次确认 + 权限校验。
        // 未注入处理器时（如单测）保持原行为，不阻断自动化流程。
        if (ConfirmResetHandler != null && !await ConfirmResetHandler())
            return;

        var before = await _repo.GetShiftStatisticsAsync();
        var stats = await _repo.ResetShiftStatisticsAsync();
        ApplyStats(stats);

        if (_audit != null)
            await _audit.LogAsync(AuditActions.ResetShiftStatistics, "shift_statistics", before: before, after: stats);
    }

    public Task SaveSerialNumberAsync()
        => _repo.SaveShiftSerialNumberAsync(SerialNumber);

    public async Task LoadQuickSwitchModelsAsync()
    {
        var list = await _repo.GetAllModelsAsync();
        QuickSwitchModels.Clear();
        foreach (var item in list)
            QuickSwitchModels.Add(item);
    }

    public async Task<bool> QuickActivateModelAsync(VacuumModelSetting model)
    {
        if (IsTesting || model == null) return false;
        if (string.Equals(ActiveModel.ModelName, model.ModelName, StringComparison.OrdinalIgnoreCase))
            return false;

        var before = await _repo.GetRuntimeSettingsAsync();
        var after = await _repo.GetRuntimeSettingsAsync();
        after.ActiveModelName = model.ModelName;
        var audit = _audit?.Create(AuditActions.ActivateModel, model.ModelName, before, after);

        await _repo.ActivateModelWithAuditAsync(model.ModelName, audit);
        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);

        await TryReloadConfigurationAsync();
        return true;
    }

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

        // 先只写偏好、不立即换肤：换肤后按钮/下拉框会停留在旧皮肤，必须重启才一致。
        App.ApplyTheme(IsDarkTheme);
        (Application.Current as App)?.RequestRestart();
    }

    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        // 保留快捷键/旧入口的循环切换；外观弹层使用 SetLanguageCommand 直接选择。
        string nextLang = RuntimeSettings.Language switch
        {
            "en-US" => "zh-CN",
            "zh-CN" => "de-DE",
            _ => "en-US"
        };
        await SetLanguageAsync(nextLang);
    }

    [RelayCommand]
    private async Task SetLanguageAsync(string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || language == RuntimeSettings.Language)
            return;

        RuntimeSettings.Language = language;
        await _repo.SaveRuntimeSettingsAsync(RuntimeSettings);
        App.ApplyLanguage(language);
        CurrentLanguageLabel = LanguageLabel(language);
        RefreshWorkflowSteps(StepIndex, _engine.CurrentSnapshot.Phase, OverallStatus);
        UpdateHardwareConnectionStatus();
        UiNotifier.Info(Loc.T("MsgLanguageSwitched", "Language switched"));
    }

    private static string LanguageLabel(string language) => language switch
    {
        "zh-CN" => "中",
        "de-DE" => "DE",
        _ => "EN"
    };

    private void TrackBackgroundTask(Task task)
    {
        lock (_backgroundTaskGate)
            _backgroundTasks.Add(task);
        _ = task.ContinueWith(
            completed =>
            {
                lock (_backgroundTaskGate)
                    _backgroundTasks.Remove(completed);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public async Task PrepareForShutdownAsync()
    {
        HardwareSafetyException? safetyError = null;
        try
        {
            await PauseMonitoringAsync();
        }
        catch (HardwareSafetyException ex)
        {
            safetyError = ex;
        }

        await SaveSerialNumberAsync();
        await ReplayPendingRecordsAsync();
        await DrainBackgroundTasksAsync();

        if (safetyError != null)
            throw safetyError;
    }

    private async Task DrainBackgroundTasksAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_backgroundTaskGate)
                tasks = _backgroundTasks.ToArray();
            if (tasks.Length == 0) return;

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "A tracked background task failed during shutdown drain");
            }
        }
    }
}
