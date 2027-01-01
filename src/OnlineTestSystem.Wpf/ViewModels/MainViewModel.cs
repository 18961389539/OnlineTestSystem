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
    Calibration,
    DeviceDebug,
    SystemSettings,
    DeviceOps,
    DatabaseMaintenance,
    Quality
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
    private readonly AuditLogger? _audit;
    private readonly TestResultCoordinator _results;
    private readonly TestRuntimeCoordinator _runtime;
    private readonly SemaphoreSlim _pendingReplayGate = new(1, 1);
    private readonly object _backgroundTaskGate = new();
    private readonly HashSet<Task> _backgroundTasks = new();
    private string _completionStepMessage = string.Empty;

    public AppRuntimeSettings RuntimeSettings { get; private set; } = new();
    public VacuumModelSetting ActiveModel { get; private set; } = new();
    private CalibrationProfile _calibration = new();

    [ObservableProperty] private string _temperatureText = "20.0";
    [ObservableProperty] private string _humidityText = "60.0";
    [ObservableProperty] private string _pressureText = "101.3";
    [ObservableProperty] private bool _isEnvironmentFallback;
    [ObservableProperty] private string _environmentQualityHint = string.Empty;
    [ObservableProperty] private string _modelNameText = "C3003-B3";
    [ObservableProperty] private string _testTimeText = "0";
    [ObservableProperty] private string _flowUnitText = "L/s";
    [ObservableProperty] private string _vacuumUnitText = "kPa";

    // ── 供电方案（与测试引擎、报告同源）─────────────────────────────────
    /// <summary>供电方案摘要：设备 + 供电类型 + 设定值 + 就绪状态。</summary>
    [ObservableProperty] private string _supplyPlanText = string.Empty;
    /// <summary>供电方案明细（悬浮提示）：冲突说明或不可用原因。</summary>
    [ObservableProperty] private string _supplyPlanDetail = string.Empty;
    /// <summary>供电方案是否可用；不可用时界面要给出警示。</summary>
    [ObservableProperty] private bool _supplyPlanAvailable = true;
    /// <summary>配方供电类型与电池产品标记冲突（需要人工改配方）。</summary>
    [ObservableProperty] private bool _supplyPlanConflict;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallVerdictText))]
    private TestVerdict _currentTestVerdict = TestVerdict.NotTested;

    private DateTimeOffset? _lastMeterUpdatedAt;
    private TestPhase _lastSnapshotPhase = TestPhase.Idle;
    private string? _activeShiftSerialNumber;
    private bool _isUnsafeState;

    private readonly DeviceHealthMonitor? _healthMonitor;
    private readonly PendingTestRecordStore? _pendingStore;
    private readonly StartupRecoveryService? _startupRecovery;
    private readonly DiskSpaceGuard? _diskGuard;

    // ── 启动恢复提示（只展示事实，不触发任何设备动作）───────────────────
    [ObservableProperty] private bool _hasIncompleteTests;
    [ObservableProperty] private string _incompleteTestsText = string.Empty;
    [ObservableProperty] private string _startupRecoveryWarning = string.Empty;
    public bool HasStartupRecoveryWarning => !string.IsNullOrWhiteSpace(StartupRecoveryWarning);

    partial void OnStartupRecoveryWarningChanged(string value)
        => OnPropertyChanged(nameof(HasStartupRecoveryWarning));

    // ── 启动零点校准提示（启动时气缸缩回+压力表清零失败才显示；成功/跳过保持为空）──
    [ObservableProperty] private string _startupZeroCalibrationWarning = string.Empty;
    public bool HasStartupZeroCalibrationWarning => !string.IsNullOrWhiteSpace(StartupZeroCalibrationWarning);

    partial void OnStartupZeroCalibrationWarningChanged(string value)
        => OnPropertyChanged(nameof(HasStartupZeroCalibrationWarning));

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
        : CurrentPhase is TestPhase.Finalizing or TestPhase.Completed && CurrentTestVerdict != TestVerdict.NotTested
            ? CurrentTestVerdict switch
            {
                TestVerdict.Passed => "OK",
                TestVerdict.Failed => "NG",
                TestVerdict.Invalid => Loc.T("TxtVerdictInvalid", "数据无效"),
                TestVerdict.Incomplete => Loc.T("TxtVerdictIncomplete", "未完成"),
                TestVerdict.EquipmentError => Loc.T("TxtVerdictEquipmentError", "设备错误"),
                _ => OverallDisplay
            }
            : CurrentPhase is TestPhase.Finalizing or TestPhase.Completed && OverallStatus == JudgementStatus.NotTested
                ? Loc.T("TxtVerdictMeasurementOnly", "仅测量")
                : OverallStatus == JudgementStatus.NotTested
                    ? Loc.T("TxtVerdictPending", "PENDING")
                    : OverallDisplay;
    [ObservableProperty] private string _stepMessage = Loc.T("TxtStepWaiting", "Waiting for test…");
    /// <summary>最近一次启动被统一守卫拒绝的明确原因，直接展示给操作员。</summary>
    [ObservableProperty] private string _startBlockReason = string.Empty;
    [ObservableProperty] private string _startBlockReasonCode = string.Empty;
    [ObservableProperty] private string _ngReasonText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecordSaveError))]
    private string _recordSaveError = string.Empty;

    public bool HasRecordSaveError => !string.IsNullOrEmpty(RecordSaveError);

    // 测试进度
    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private int _totalSteps;
    [ObservableProperty] private int _stepRemainingSeconds;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallVerdictText))]
    private TestPhase _currentPhase = TestPhase.Idle;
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
            if (IsEmergencyStopActive)
                return "Danger";
            if (_configurationBlocked || _isUnsafeState || HasHardwareWarning
                || CurrentPhase is TestPhase.Failed or TestPhase.WaitingNgConfirm)
                return "Danger";
            if (IsTesting)
                return "Active";
            if (CurrentPhase == TestPhase.Completed)
            {
                if (OverallStatus == JudgementStatus.Ok)
                    return IsProductReleased ? "Success" : "Warning";
                return "Warning";
            }
            return HasBarcode || !UseBarcode ? "Ready" : "Info";
        }
    }

    /// <summary>主操作卡「开始测试」按钮（现场无键盘鼠标，必须可点击/触摸启动）；F9 仍保留为快捷键。</summary>
    [RelayCommand]
    private void StartTest() => RequestStart();

    /// <summary>请求引擎启动一次测试（产品开测前不带电，由操作员显式启动）。</summary>
    public void RequestStart()
    {
        // 磁盘不足时禁止开测：结果既写不进库、也可能写不进待补存队列，
        // 继续生产只会产出无法追溯的数据。必须明确报警，而不是静默降级。
        if (_diskGuard != null)
        {
            var assessment = _diskGuard.Assess();
            if (!assessment.CanStartTest)
            {
                var detail = assessment.BlockingDetail ?? string.Empty;
                var message = Loc.F(
                    "MsgDiskSpaceBlocked",
                    "Cannot start a test: free disk space is below the safety threshold ({0}). Free space or contact maintenance.",
                    detail);
                StartupRecoveryWarning = message;
                UiNotifier.Error(message);
                return;
            }
        }

        // 操作员身份与磁盘空间等宿主事实由引擎的 PrepareStartRequest / AugmentStartContext
        // 在统一启动入口刷新，界面按钮、F9 和 IO 启动按钮都走同一套校验。
        _engine.RequestStart();
    }

    /// <summary>
    /// 主操作卡「开始测试」按钮是否显示：仅待机/等待启动阶段展示；
    /// 测试中、已完成、NG 待确认、配置暂停、安全锁存或硬件告警时由各自提示/按钮接管。
    /// 精简模式下按钮的使能状态是能否开测的唯一提示。
    /// </summary>
    public bool ShowStartTestButton => !IsTesting
        && CurrentPhase is TestPhase.Idle or TestPhase.WaitingStart
        && !_configurationBlocked
        && !_isUnsafeState
        && !HasHardwareWarning
        && !IsEmergencyStopActive;

    /// <summary>
    /// 「开始测试」按钮是否可用：引擎尚未进入等待启动（监控未启动）或条码未就绪/不合格时禁用，
    /// 由卡片说明文字给出原因；最终是否放行仍由引擎统一启动守卫裁决。
    /// 条码合格与守卫共用 <see cref="BarcodeValidation.IsValid"/> 口径（格式正则 + SN 比对）。
    /// </summary>
    public bool CanStartTest => ShowStartTestButton
        && CurrentPhase == TestPhase.WaitingStart
        && (!UseBarcode || (HasBarcode && BarcodeValidation.IsValid(ActiveModel, BarcodeInput)));

    /// <summary>
    /// 主操作卡精简模式：待机/等待启动且没有启动被拒原因时，卡内只保留「开始测试」按钮；
    /// 能否点击直接由按钮使能（<see cref="CanStartTest"/>）表达，不再显示状态文字提示；
    /// 操作说明只放在按钮 ToolTip 与帮助文档里，避免标题/说明/进度把同一句话说三遍、占掉半张卡。
    /// 启动被拒原因、测试中、NG 待确认、完成、告警等状态恢复完整卡片，动态信息一条都不隐藏。
    /// </summary>
    public bool IsOperatorActionCompact => ShowStartTestButton && string.IsNullOrWhiteSpace(StartBlockReason);

    public string OperatorActionStateText
    {
        get
        {
            if (IsEmergencyStopActive)
                return Loc.T("ActionStateEmergencyStop", "EMERGENCY STOP");
            if (_configurationBlocked || HasHardwareWarning)
                return Loc.T("ActionStateNotReady", "Not ready");
            if (_isUnsafeState || CurrentPhase == TestPhase.Failed)
                return Loc.T("ActionStateStopped", "Stopped");
            if (CurrentPhase == TestPhase.WaitingNgConfirm)
                return Loc.T("ActionStateNgHold", "Waiting for confirmation");
            if (IsTesting)
                return Loc.T("ActionStateTesting", "Testing");
            if (CurrentPhase == TestPhase.Completed)
                return OverallStatus == JudgementStatus.Ok
                    ? Loc.T("ActionStateCompleteOk", "Test OK")
                    : Loc.T("ActionStateCompleteNg", "Test NG");
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionStateScan", "Scan barcode");
            if (UseBarcode && !BarcodeValidation.IsValid(ActiveModel, BarcodeInput))
                return Loc.T("ActionStateBarcodeInvalid", "Invalid barcode");
            return Loc.T("ActionStateReadyStart", "Ready to start");
        }
    }

    public string OperatorActionTitle
    {
        get
        {
            if (IsEmergencyStopActive)
                return Loc.T("ActionTitleEmergencyStop", "Emergency stop pressed");
            if (_configurationBlocked)
                return Loc.T("ActionTitleBlocked", "Production paused");
            if (_isUnsafeState)
                return Loc.T("ActionTitleUnsafe", "Keep the test bench powered off");
            if (HasHardwareWarning)
                return Loc.T("ActionTitleHardware", "Check the connected equipment");
            if (CurrentPhase == TestPhase.WaitingNgConfirm)
                return Loc.T("ActionTitleNgHold", "NG detected - stopped for confirmation");
            if (IsTesting || CurrentPhase == TestPhase.Failed)
                return StepMessage;
            if (CurrentPhase == TestPhase.Completed)
            {
                if (OverallStatus == JudgementStatus.Ok)
                    return IsProductReleased
                        ? Loc.T("ActionTitleReleasedOk", "测量合格，允许放行")
                        : Loc.T("ActionTitleReleaseHeld", "测量合格，禁止放行");
                if (OverallStatus == JudgementStatus.Ng)
                    return Loc.T("ActionTitleResultNg", "Test did not pass");
            }
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionTitleScan", "Scan the product barcode");
            if (UseBarcode && !BarcodeValidation.IsValid(ActiveModel, BarcodeInput))
                return Loc.T("ActionTitleBarcodeInvalid", "Invalid barcode - scan again");
            return Loc.T("ActionTitleStart", "Click \"Start test\" to begin");
        }
    }

    public string OperatorActionDetail
    {
        get
        {
            if (IsEmergencyStopActive)
                return Loc.T("ActionDetailEmergencyStop",
                    "The test was stopped and outputs were cut. Clear the fault and reset the emergency stop button before continuing.");
            if (CurrentPhase == TestPhase.WaitingNgConfirm)
                return Loc.T("ActionDetailNgHold",
                    "Power was cut and outputs were reset. Inspect the product, then choose Continue remaining steps or End as NG.");
            if (!string.IsNullOrWhiteSpace(StartBlockReason))
                return StartBlockReason;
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
                if (OverallStatus == JudgementStatus.Ok && !IsProductReleased
                    && !string.IsNullOrWhiteSpace(ReleaseReasonText))
                    return ReleaseReasonText;
                return Loc.T("ActionDetailComplete",
                    "The result was saved. Power off the unit, then prepare the next product.");
            }
            if (UseBarcode && !HasBarcode)
                return Loc.T("ActionDetailScan",
                    "Scan or type the barcode. It will be locked automatically when the test starts.");
            if (UseBarcode && !BarcodeValidation.IsValid(ActiveModel, BarcodeInput))
                return !BarcodeMatchRule.IsSatisfied(ActiveModel, BarcodeInput)
                    ? Loc.T("StartBlockedBarcodeMatchInvalid",
                        "The scanned SN does not contain the required text configured in the recipe.")
                    : Loc.T("StartBlockedBarcodeInvalid",
                        "Scan a valid barcode before starting the test.");
            if (RuntimeSettings.EnableStandbyProductDetection && !IsManualTestMode && (!UseBarcode || IsBarcodeConfirmed))
            {
                return UseBarcode
                    ? Loc.F("ActionDetailStandbyDetectionBarcode",
                        "Barcode {0} confirmed. Insert the product; the test starts automatically when it is detected.",
                        BarcodeInput.Trim())
                    : Loc.T("ActionDetailStandbyDetection",
                        "Insert the product; the test starts automatically when it is detected. You can also click Start test.");
            }
            if (UseBarcode)
                return Loc.F("ActionDetailProgrammableStartBarcode",
                    "Barcode {0} is ready. Click \"Start test\"; the programmable supply will apply the rated voltage/frequency.",
                    BarcodeInput.Trim());
            return Loc.T("ActionDetailProgrammableStart",
                "Click \"Start test\"; the system applies the rated voltage/frequency and powers the unit.");
        }
    }

    public string OperatorActionProgressText
    {
        get
        {
            if (CurrentPhase == TestPhase.WaitingNgConfirm)
                return Loc.T("ActionMetricNgHold", "Stopped · waiting for confirmation");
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
            return Loc.T("ActionMetricReadyStart", "Waiting for start");
        }
    }

    public string BarcodeStatusText
    {
        get
        {
            if (IsTesting)
                return Loc.T("TxtBarcodeLocked", "Locked for this test");
            if (UseBarcode && HasBarcode && !BarcodeMatchRule.IsSatisfied(ActiveModel, BarcodeInput))
                return Loc.T("TxtBarcodeMatchFailed", "SN does not contain required text");
            if (UseBarcode && HasBarcode && !BarcodeValidation.IsFormatValid(BarcodeInput, ActiveModel.BarcodePattern))
                return Loc.T("TxtBarcodeInvalid", "Barcode does not match the required pattern");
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
    public bool CanPrintLastLabel => HasLastTest && !IsTesting;
    public bool CanViewLastDetail => HasLastTest && !IsTesting;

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
    [NotifyPropertyChangedFor(nameof(IsCalibrationPage))]
    [NotifyPropertyChangedFor(nameof(IsDeviceDebugPage))]
    [NotifyPropertyChangedFor(nameof(IsSystemSettingsPage))]
    [NotifyPropertyChangedFor(nameof(IsDeviceOpsPage))]
    [NotifyPropertyChangedFor(nameof(IsDatabaseMaintenancePage))]
    [NotifyPropertyChangedFor(nameof(IsQualityPage))]
    private WorkbenchPage _currentPage = WorkbenchPage.TestBench;

    public bool IsTestBenchPage => CurrentPage == WorkbenchPage.TestBench;
    public bool IsHistoryPage => CurrentPage == WorkbenchPage.History;
    public bool IsModelSettingsPage => CurrentPage == WorkbenchPage.ModelSettings;
    public bool IsCalibrationPage => CurrentPage == WorkbenchPage.Calibration;
    public bool IsDeviceDebugPage => CurrentPage == WorkbenchPage.DeviceDebug;
    public bool IsSystemSettingsPage => CurrentPage == WorkbenchPage.SystemSettings;
    public bool IsDeviceOpsPage => CurrentPage == WorkbenchPage.DeviceOps;
    public bool IsDatabaseMaintenancePage => CurrentPage == WorkbenchPage.DatabaseMaintenance;
    public bool IsQualityPage => CurrentPage == WorkbenchPage.Quality;

    [ObservableProperty] private bool _isDarkTheme = App.IsDarkTheme;

    [ObservableProperty] private string _currentLanguageLabel = "EN";
    [ObservableProperty] private bool _isOnboardingVisible;

    public ObservableCollection<WorkflowStepItem> WorkflowSteps { get; } = new();
    public ObservableCollection<WaveformSample> WaveformSamples { get; } = new();
    private const int MaxWaveformPoints = 50;

    [ObservableProperty] private bool _isMockMode = true;
    [ObservableProperty] private bool _isMockPoweredOn;
    /// <summary>
    /// 旧版手动测试模式：开测时人工输入一次电参数，整轮沿用；不读取电参数仪、不自动上电。
    /// 与旧版主界面 AutoTest / ManualTest 一样，属于本次运行的操作模式（默认自动）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoTestMode))]
    private bool _isManualTestMode;
    [ObservableProperty] private string _hardwareWarning = string.Empty;
    [ObservableProperty] private string _hardwareWarningDetail = string.Empty;
    [ObservableProperty] private bool _hasHardwareWarning;
    [ObservableProperty] private bool _areHardwarePortsConnected;
    [ObservableProperty] private bool _hardwareStatusHealthy;
    [ObservableProperty] private bool? _isLiveElectricAvailable;
    [ObservableProperty] private string _hardwareConnectionStatus = string.Empty;
    [ObservableProperty] private string _hardwareConnectionDetails = string.Empty;
    [ObservableProperty] private string _lastMeterUpdateText = string.Empty;

    public bool IsAutoTestMode => !IsManualTestMode;
    /// <summary>测试进行中或等待 NG 确认时不允许切换自动/手动模式。</summary>
    public bool CanChangeTestMode => !IsTesting && CurrentPhase != TestPhase.WaitingNgConfirm;

    public Func<Task<string?>>? RequestBarcodeHandler { get; set; }
    /// <summary>手动测试模式下请求一次电参数输入（电压、电流、功率因数）；返回 null 表示取消。</summary>
    public Func<Task<ManualElectricInput?>>? RequestManualElectricInputHandler { get; set; }
    public Func<Task<bool>>? ConfirmResetHandler { get; set; }
    /// <summary>启动电压偏差确认（参数为实测与设定差值 V）；旧版口径下由操作员决定是否继续。</summary>
    public Func<double, Task<bool>>? ConfirmVoltageMismatchHandler { get; set; }
    /// <summary>上电失败（实测电压 &lt; 1V）重试确认；返回 true 重读一次，false 中止。</summary>
    public Func<Task<bool>>? ConfirmPowerOnRetryHandler { get; set; }

    public MainViewModel(
        OnlineTestRepository repo,
        HardwareManager hw,
        TestEngine engine,
        LabelPrintService? labelPrinter = null,
        DeviceHealthMonitor? healthMonitor = null,
        AuditLogger? audit = null,
        PendingTestRecordStore? pendingStore = null,
        QualityAlertService? alertService = null,
        TestRuntimeCoordinator? runtime = null,
        TestResultCoordinator? results = null,
        StartupRecoveryService? startupRecovery = null,
        DiskSpaceGuard? diskGuard = null)
    {
        _repo = repo;
        _hw = hw;
        _engine = engine;
        _audit = audit;
        _runtime = runtime ?? new TestRuntimeCoordinator(repo, hw, engine, healthMonitor);
        _results = results ?? new TestResultCoordinator(repo, pendingStore, labelPrinter, alertService);
        _startupRecovery = startupRecovery;
        _diskGuard = diskGuard;

        // 就绪灯只读既有状态，所以这里只留引用，不上报、不新增轮询。
        _healthMonitor = healthMonitor;
        _pendingStore = pendingStore;

        if (_healthMonitor != null)
            _healthMonitor.HealthChanged += OnDeviceHealthChanged;

        _hw.FrameLogged += msg => Log.Information("{HardwareFrame}", msg);
        _engine.LogMessage += msg => Log.Warning("{EngineLog}", msg);
        _engine.SnapshotUpdated += OnSnapshotUpdated;
        _engine.LiveUpdated += OnLiveUpdated;
        _engine.EmergencyStopChanged += OnEmergencyStopChanged;
        _engine.GetCurrentBarcode = () => BarcodeInput;
        _engine.IsUseBarcodeEnabled = () => UseBarcode;
        _engine.AugmentStartContext = ctx => ctx with
        {
            ConfigurationBlocked = _configurationBlocked,
            // 统一启动守卫也拦磁盘不足：IO 启动按钮不经过界面按钮的前置检查，不能成为绕过口。
            DiskSpaceBlocked = _diskGuard != null && !_diskGuard.Assess().CanStartTest,
            // 业务侧失败标记同步更新，不依赖延迟执行的 UI 刷新；其余状态保留作兜底。
            HasPendingSaveFailure = _saveFailurePending
                                    || ResultPersistenceStatus == ResultSaveState.Failed
                                    || HasRecordSaveError
                                    || (_pendingStore?.Count() ?? 0) > 0,
            BarcodeRequired = UseBarcode,
            Barcode = BarcodeInput
        };
        // IO 启动按钮在后台线程触发 RequestStart：操作员随记录冻结，单机模式统一记为本机身份。
        _engine.PrepareStartRequest = () =>
        {
            _engine.CurrentOperatorUserName = LocalUser.UserName;
            _engine.CurrentOperatorDisplayName = LocalUser.DisplayName;
        };
        _engine.RequestBarcodeAsync += () =>
            RequestBarcodeHandler != null ? RequestBarcodeHandler() : Task.FromResult<string?>(null);
        _engine.ConfirmVoltageMismatchAsync += diff =>
            ConfirmVoltageMismatchHandler != null
                ? ConfirmVoltageMismatchHandler(diff)
                : Task.FromResult(true);
        _engine.ConfirmPowerOnRetryAsync += () =>
            ConfirmPowerOnRetryHandler != null
                ? ConfirmPowerOnRetryHandler()
                : Task.FromResult(false);
        _engine.RequestManualElectricInputAsync += () =>
            RequestManualElectricInputHandler != null
                ? RequestManualElectricInputHandler()
                : Task.FromResult<ManualElectricInput?>(null);
        _engine.TestCompletedAsync += OnTestCompletedAsync;
        _engine.TestRunCompletedAsync += OnTestRunCompletedAsync;
        _engine.RawDataPersistenceFailed += OnRawDataPersistenceFailed;
        // 统一放行所需的宿主事实：模拟模式、条码确认、真实落库结果。引擎在收尾后据此调用 IProductReleasePolicy。
        _engine.IsSimulationMode = () => IsMockMode || Training.IsActive || RuntimeSettings.UseMockHardware;
        _engine.IsBarcodeConfirmed = () => IsBarcodeConfirmed;
        _engine.GetRecordSaveStatus = record => GetRecordSaveStatus(record.RecId);

        // 初始按默认配方生成测量区行；配置载入成功后 ApplyModelToUi 会按实际配方重建。
        RebuildMeasurementRows();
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
        // 启动恢复只读磁盘与数据库，绝不调用硬件，避免断电后自动复位设备。
        report?.Invoke(Loc.T("SplashRetryingPending", "Retrying unsaved test results..."), 0.45);
        if (_startupRecovery != null)
        {
            var recovery = await _startupRecovery.RunAsync();
            ApplyStartupRecovery(recovery);
        }
        else
        {
            await ReplayPendingRecordsAsync();
        }

        if (configured)
        {
            report?.Invoke(Loc.T("SplashConnectHardware", "Connecting hardware..."), 0.65);
            // 启动专属：硬件连上后先缩回四路堵孔气缸通大气，再执行压力表仪表内零点校准（失败不阻断启动）。
            var errors = await _runtime.StartAsync(
                new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _calibration),
                runStartupZeroCalibration: true,
                report: message => report?.Invoke(message, 0.78));
            UpdateHardwareWarning(errors);
            ApplyStartupZeroCalibration(_runtime.LastStartupZeroCalibration);
        }

        IsLiveElectricAvailable = null;
        LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
        report?.Invoke(Loc.T("SplashReady", "Ready"), 1.0);
    }

    /// <summary>把启动零点校准结果翻译成界面提示；跳过（设备离线）不在此重复报警。</summary>
    private void ApplyStartupZeroCalibration(StartupZeroCalibrationResult? result)
        => StartupZeroCalibrationWarning = StartupZeroCalibrationPresenter.ToWarning(result);

    /// <summary>把启动恢复结果翻译成界面提示；不触发任何设备动作。</summary>
    private void ApplyStartupRecovery(StartupRecoveryReport report)
    {
        var result = report.Results;

        if (result.IncompleteTests.Count > 0)
        {
            HasIncompleteTests = true;
            var latest = result.IncompleteTests[^1];
            IncompleteTestsText = Loc.F(
                "MsgIncompleteTestsFound",
                "{0} unfinished test(s) found from the previous session. Latest: barcode {1}, model {2}, started {3:yyyy-MM-dd HH:mm}. Confirm the bench state before starting a new test.",
                result.IncompleteTests.Count,
                string.IsNullOrWhiteSpace(latest.Sn) ? "-" : latest.Sn,
                string.IsNullOrWhiteSpace(latest.ModelName) ? "-" : latest.ModelName,
                latest.StartedAt);

            foreach (var run in result.IncompleteTests)
            {
                Log.Warning(
                    "Unfinished test run found: RecId={RecId}, Model={Model}, Sn={Sn}, StartedAt={StartedAt}, Step={Step}/{Total}",
                    run.RecId, run.ModelName, run.Sn, run.StartedAt, run.StepIndex, run.TotalSteps);
            }
        }

        RefreshPendingCount();
        RefreshReadiness();

        _saveFailurePending = result.PendingRemaining > 0;
        if (result.PendingRemaining > 0)
        {
            RecordSaveError = Loc.F(
                "MsgRecordQueuePending",
                "{0} test result(s) are waiting to be saved. They will be retried automatically.",
                result.PendingRemaining);
        }

        if (!report.DiskSpace.CanStartTest)
        {
            var lowest = report.DiskSpace.LowestAvailable;
            StartupRecoveryWarning = Loc.F(
                "MsgDiskSpaceLowBody",
                "Low disk space: {0:0.00} GB free at {1}. Production is blocked until space is freed.",
                lowest?.AvailableGb ?? 0,
                lowest?.Path ?? "-");
            Log.Error(
                "Disk space below safety threshold: {Path}, available={AvailableBytes}, minimum={MinimumBytes}",
                lowest?.Path, lowest?.AvailableBytes, lowest?.MinimumBytes);
        }

        if (result.PendingSaved > 0 || result.JournalRecordsRecovered > 0)
        {
            Log.Information(
                "Startup recovery completed: pending saved={Saved}, journal recovered={Journal}, already persisted={Already}",
                result.PendingSaved, result.JournalRecordsRecovered, result.JournalAlreadyPersisted);
        }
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
        _calibration = configuration.Calibration;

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
                new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _calibration));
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
            _calibration = display.Calibration;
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
        // 配方变了：吸入上下限与步骤标题不能沿用旧配方的变更检测缓存。
        _lastAppliedInletLimitStep = null;
        _lastWorkflowKey = null;
        ApplyInletLimits(ActiveModel.GetStepLimit(TestSteps.Eta1));
        VacUp = vacLimit.VacHi.ToString("0.##");
        VacLo = vacLimit.VacLo.ToString("0.##");
        CurrentLanguageLabel = LanguageLabel(RuntimeSettings.Language);
        IsDarkTheme = App.IsDarkTheme;
        RefreshSupplyPlan();

        // 中栏测量行完全跟随配方：步骤开关、每步判定项、每步限值与单位都在这里重建；
        // 重建后用最近一次快照回填（切换配方后旧值只保留同键步骤×指标的数值）。
        RebuildMeasurementRows();
        ApplyMeasurementValues(_lastAppliedSnapshot);
        NotifyOperatorStateChanged();
    }

    /// <summary>
    /// 刷新供电方案显示。主界面显示的供电口径必须与引擎、报告完全一致，
    /// 所以这里调用的是同一个解析服务，而不是自己拼一段文字。
    /// </summary>
    private void RefreshSupplyPlan()
    {
        var availability = HardwareAvailability.FromSettings(
            RuntimeSettings,
            _hw.AcPowerSource.IsConnected,
            _hw.PowerSupply.IsConnected);

        var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(
            ActiveModel, availability, RuntimeSettings.TestVoltage);

        string device = plan.Device switch
        {
            SupplyDeviceKind.AcPowerSource => Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)"),
            SupplyDeviceKind.DcPowerSupply => Loc.T("SupplyPlanDeviceDc", "PSU (DC)"),
            _ => Loc.T("SupplyPlanRelay", "Relay direct supply")
        };

        string frequency = plan.SupplyType == PowerSupplyType.Dc
            ? string.Empty
            : $" / {plan.RatedFrequencyHz:0.##} Hz";

        // 试验电压取全局 RATEVOLTAGE；程控供电显示电压/频率，继电器直供另标注 relay。
        string setpoints = plan.RequiresProgrammableDevice
            ? $"{plan.TestVoltage:0.##} V{frequency}"
            : $"{plan.TestVoltage:0.##} V{frequency} ({Loc.T("SupplyPlanRelayShort", "relay")})";

        string status = plan.IsAvailable
            ? Loc.T("SupplyPlanReady", "ready")
            : Loc.T("SupplyPlanNotReady", "not ready");

        SupplyPlanText = Loc.F("SupplyPlanSummary", "{0} · {1} · {2}", device, setpoints, status);
        SupplyPlanAvailable = plan.IsAvailable;
        SupplyPlanConflict = plan.HasConfigurationConflict;

        SupplyPlanDetail = plan.HasConfigurationConflict
            ? Loc.F(
                "SupplyPlanConflictDetail",
                "The recipe supply type ({0}) conflicts with the battery-product flag; testing runs on the DC supply.",
                plan.ConfiguredSupplyType == PowerSupplyType.Ac ? "AC" : "DC")
            : plan.ReasonCode is SupplyPlanReasonCodes.None or SupplyPlanReasonCodes.RelayDirectSupply
                ? string.Empty
                : Loc.F("SupplyPlanReasonDetail", "Supply unavailable: {0}", DescribeSupplyReason(plan.ReasonCode));
    }

    /// <summary>供电方案原因码 → 可读文案。</summary>
    private string DescribeSupplyReason(string reasonCode) => reasonCode switch
    {
        SupplyPlanReasonCodes.AcSourceDisabled => Loc.T("ErrSupplyAcSourceDisabled", "AC power source is disabled"),
        SupplyPlanReasonCodes.AcSourceOffline => Loc.T("ErrSupplyAcSourceOffline", "AC power source is not connected"),
        SupplyPlanReasonCodes.DcSupplyDisabled => Loc.T("ErrSupplyDcSupplyDisabled", "DC power supply is disabled"),
        SupplyPlanReasonCodes.DcSupplyOffline => Loc.T("ErrSupplyDcSupplyOffline", "DC power supply is not connected"),
        SupplyPlanReasonCodes.InvalidConfiguration => Loc.T("ErrSupplyInvalidConfiguration", "Supply settings are invalid"),
        SupplyPlanReasonCodes.RelayDirectSupply => Loc.T("ErrSupplyRelayMode", "Relay direct supply is not wired to the test engine"),
        _ => reasonCode
    };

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

    private async Task OnTestRunCompletedAsync(TestRunData data)
    {
        if (IsMockMode) return;
        try
        {
            await _repo.SaveTestRunAsync(data);
        }
        catch (Exception ex)
        {
            // 明细/归档落库失败必须让引擎看见：后台队列据此保留 Journal，下次启动重放。
            Log.Warning(ex, "Failed to persist raw test run data for {RecId}", data.Run.RecId);
            throw;
        }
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
            new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _calibration));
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

        // 手动测试模式不读取电参数仪：ZWD415 离线/打开失败不再阻断开测（旧版手动模式允许无电表）。
        var activeErrors = IsManualTestMode
            ? errors.Where(e => !IsIgnoredHardwareErrorInManualMode(e)).ToArray()
            : errors;

        if (activeErrors.Count == 0)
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
            foreach (var error in activeErrors)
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

            HardwareWarningDetail = Loc.T("MsgHardwareOfflinePrefix", "Serial offline: ") + string.Join(" | ", activeErrors);
        }

        UpdateHardwareConnectionStatus();
    }

    private bool IsIgnoredHardwareErrorInManualMode(string error)
    {
        if (!IsManualTestMode) return false;
        string trimmed = error.TrimStart();
        // 手动模式不读电表、也不自动上电：电表与供电设备的离线不阻塞开始测试。
        return trimmed.StartsWith("ZWD415", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("PSU", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("HEC-1110", StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct ConnectionFingerprint(
        bool UseMock,
        bool Io,
        bool Pressure,
        bool Electric,
        bool TempHumi,
        bool PowerSupply,
        bool AcSource,
        bool TempHumiEnabled,
        bool PowerSupplyEnabled,
        bool AcSourceEnabled,
        bool? LiveAvailable,
        string Language);
    private ConnectionFingerprint? _lastConnectionFingerprint;

    private void UpdateHardwareConnectionStatus()
    {
        // 串口状态/实时可用性/语言都没变时直接返回，避免每帧重建文案与供电方案。
        var fingerprint = new ConnectionFingerprint(
            _hw.UseMock,
            _hw.IO.IsConnected,
            _hw.Pressure.IsConnected,
            _hw.Electric.IsConnected,
            _hw.TempHumi.IsConnected,
            _hw.PowerSupply.IsConnected,
            _hw.AcPowerSource.IsConnected,
            RuntimeSettings.EnableTempHumiSensor,
            RuntimeSettings.EnablePowerSupply,
            RuntimeSettings.EnableAcPowerSource,
            IsLiveElectricAvailable,
            RuntimeSettings.Language ?? string.Empty);
        if (_lastConnectionFingerprint == fingerprint) return;
        _lastConnectionFingerprint = fingerprint;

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
            (Loc.T("DevElectric", "Power meter (ZWD415)"), _hw.Electric.IsConnected, true),
            (Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"), _hw.TempHumi.IsConnected, RuntimeSettings.EnableTempHumiSensor),
            (Loc.T("DevPowerSupply", "DC power supply (PSU)"), _hw.PowerSupply.IsConnected, RuntimeSettings.EnablePowerSupply),
            (Loc.T("DevAcPowerSource", "AC power source (HEC-1110)"), _hw.AcPowerSource.IsConnected, RuntimeSettings.EnableAcPowerSource)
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

        // 串口状态变了，供电方案的就绪状态也跟着变。
        RefreshSupplyPlan();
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
