using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

public sealed partial class TestEngine : IAsyncDisposable
{
    /// <summary>
    /// 最近一次全开步骤"系数生效前"的读数。只供标定页做 What-If 试算，不参与判定。
    /// 刻意只留最近一次：留历史会把内存和"这条记录用的是哪个档"的责任搅在一起。
    /// </summary>
    public CalibrationRawSample? LastRawSample { get; private set; }

    /// <summary>
    /// 待机监控轮询周期配置（按运行状态区分的周期、环境刷新、退避与日志合并窗口）。
    /// 写入时按安全范围钳制；安全相关周期（断电复位/Unsafe）不允许比已验证的 250ms 更慢。
    /// </summary>
    public MonitorPollingOptions MonitorPolling
    {
        get => Volatile.Read(ref _monitorPolling);
        set => Volatile.Write(ref _monitorPolling, (value ?? MonitorPollingOptions.Default).Normalized());
    }

    /// <summary>
    /// 实时电参数展示是否活跃。页面不可见/窗口最小化时宿主可置 false：
    /// 监控与安全判定继续按周期读取电表，但不再向 UI 发送非必要的实时帧；恢复时立即补发最新一帧。
    /// </summary>
    public bool IsLiveDisplayActive => Volatile.Read(ref _liveDisplayActive) != 0;

    public void SetLiveDisplayActive(bool active)
    {
        int next = active ? 1 : 0;
        if (Interlocked.Exchange(ref _liveDisplayActive, next) == next) return;
        if (!active) return;
        Interlocked.Exchange(ref _forceLivePublish, 1);
        WakeMonitor();
    }

    private readonly IIOController _io;
    private readonly IPressureMeter _pressure;
    private readonly IElectricMeter _electric;
    private readonly ITempHumiSensor _tempHumi;
    private readonly IPowerSupply? _powerSupply;
    private readonly IAcPowerSource? _acPowerSource;
    private readonly Dictionary<string, ITestStep> _steps;
    private readonly ITestStartGuard _startGuard;
    private SupplyController _supply;

    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _redLightCts;
    private Task? _loopTask;
    private Task? _redLightTask;
    private readonly SemaphoreSlim _sequenceGate = new(1, 1);
    private int _isExecuting;

    private VacuumModelSetting _model = new();
    private AppRuntimeSettings _settings = new();
    private double _testVoltage = 220;
    private SupplyPlan _supplyPlan = new();
    private IoChannelMapping _ioMap = IoChannelMapping.Default;
    // 旧版电压口径：只有一套标定系数，不再按 150V 分界选 Amend3a / Amend3b。
    private CalibrationProfile _calibration = new() { StandardVoltage = 220 };

    private bool _waitingPowerOffAfterTest;
    private DateTimeOffset? _resetCurrentQualifiedAt;
    private int _manualTestMode;
    private ElectricReading? _manualElectricReading;
    private int _startRequested;
    private MonitorPollingOptions _monitorPolling = MonitorPollingOptions.Default;
    private readonly SemaphoreSlim _monitorWake = new(0, 1);
    private int _liveDisplayActive = 1;
    private int _forceLivePublish;
    private long _lastLiveNotifyTick;
    private int _stepIndex;
    private int _totalSteps;
    private DateTime _holdMessageUntilUtc = DateTime.MinValue;

    /// <summary>最近一次采样失败的原因，供调用方给出可区分的中止提示（避免只显示笼统的 Sample Error）。</summary>
    private string? _lastSampleFailure;

    /// <summary>
    /// 数据质量处理层参数。正式测试采用何种处理方法与阈值由测试方法和设备验证结果决定，
    /// 随测试记录冻结（见 DataQualityReport）。修改后对下一次测试生效。
    /// </summary>
    public DataQualityOptions DataQualityOptions { get; set; } = DataQualityOptions.Default;

    /// <summary>数据质量报警事件（传感器冻结、连续离群、漂移等），供宿主界面提示或远程告警。</summary>
    public event Action<DataQualityAlarm>? DataQualityAlarmRaised;

    private DataQualityReport _currentDataQuality = new();
    private DataQualityStreamMonitor? _stepQualityMonitor;
    private DataQualityStreamMonitor _environmentQualityMonitor = new(DataQualityOptions.Default, "Environment", "Monitor");
    private readonly HashSet<string> _runAlarmKeys = new(StringComparer.Ordinal);

    /// <summary>本次测试的操作员快照，由宿主在启动测试前注入；报告追溯用。</summary>
    public string CurrentOperatorUserName { get; set; } = string.Empty;
    public string CurrentOperatorDisplayName { get; set; } = string.Empty;

    /// <summary>当前测试已采集的原始采样点；每步 3 点，测试完成后随记录落库。</summary>
    private readonly List<ReportSamplePoint> _currentSamplePoints = new();
    private readonly List<StepStabilityResult> _currentStabilityResults = new();
    private string _currentStepId = string.Empty;
    private CalibrationProfile _activeCalibration = new();
    private EnvironmentReading _activeEnvironment = new(20, 60, 101.3);
    private DateTime _currentTestStartedUtc;

    public TestSnapshot CurrentSnapshot { get; private set; } = new();

    /// <summary>
    /// 当前配方的供电方案（全系统唯一真源）。主界面显示、启动判定、上电动作与报告
    /// 都取这一份结果，避免「界面看的是交流、引擎上的是直流」这类分叉。
    /// </summary>
    public SupplyPlan CurrentSupplyPlan => _supplyPlan;

    /// <summary>测试流程是否正在跑：自动重连必须避开这段窗口，否则会打断采样。</summary>
    public bool IsTesting => Volatile.Read(ref _isExecuting) != 0;

    /// <summary>低频结构/判定/环境快照更新：只在阶段、判定或环境等状态变化时触发。</summary>
    public event Action<TestSnapshot>? SnapshotUpdated
    {
        add
        {
            if (value is null) return;
            lock (_handlerGate)
            {
                _snapshotUpdatedHandlers += value;
                _snapshotUpdatedCache = FlattenHandlers(_snapshotUpdatedHandlers);
            }
        }
        remove
        {
            if (value is null) return;
            lock (_handlerGate)
            {
                _snapshotUpdatedHandlers -= value;
                _snapshotUpdatedCache = FlattenHandlers(_snapshotUpdatedHandlers);
            }
        }
    }

    /// <summary>高频实时信号更新（电表读数 / 测试计时，约 250ms 一拍），与结构快照分开发布。</summary>
    public event Action<LiveSnapshot>? LiveUpdated
    {
        add
        {
            if (value is null) return;
            lock (_handlerGate)
            {
                _liveUpdatedHandlers += value;
                _liveUpdatedCache = FlattenHandlers(_liveUpdatedHandlers);
            }
        }
        remove
        {
            if (value is null) return;
            lock (_handlerGate)
            {
                _liveUpdatedHandlers -= value;
                _liveUpdatedCache = FlattenHandlers(_liveUpdatedHandlers);
            }
        }
    }

    /// <summary>实时信号版本号；每次发布实时信号自增，结构快照发布时携带当前值。</summary>
    private long _liveRevision;
    private ElectricReading _latestLiveElectric;
    private DateTimeOffset? _latestLiveUpdatedAt;
    private bool? _latestLiveAvailable;
    private double? _latestLiveFlow;
    private double? _latestLiveVacuum;
    private readonly object _handlerGate = new();
    private readonly object _publishGate = new();
    private Action<TestSnapshot>? _snapshotUpdatedHandlers;
    private Action<TestSnapshot>[] _snapshotUpdatedCache = Array.Empty<Action<TestSnapshot>>();
    private Action<LiveSnapshot>? _liveUpdatedHandlers;
    private Action<LiveSnapshot>[] _liveUpdatedCache = Array.Empty<Action<LiveSnapshot>>();

    private static Action<T>[] FlattenHandlers<T>(Action<T>? handlers)
    {
        if (handlers is null) return Array.Empty<Action<T>>();
        Delegate[] list = handlers.GetInvocationList();
        var result = new Action<T>[list.Length];
        for (int i = 0; i < list.Length; i++)
            result[i] = (Action<T>)list[i];
        return result;
    }
    public event Func<Task<string?>>? RequestBarcodeAsync;

    /// <summary>
    /// 旧版手动测试模式：不读电参数仪（监控与采样均使用人工输入值）、不自动上电；
    /// 每轮测试开始前通过 <see cref="RequestManualElectricInputAsync"/> 输入一次电参数，
    /// 整轮测试（所有步骤/孔位）沿用该组数值，下一次测试重新输入。
    /// </summary>
    public bool ManualTestMode
    {
        get => Volatile.Read(ref _manualTestMode) != 0;
        set
        {
            int next = value ? 1 : 0;
            if (Interlocked.Exchange(ref _manualTestMode, next) == next) return;
            if (!value) _manualElectricReading = null;
            WakeMonitor();
        }
    }

    /// <summary>
    /// 手动测试模式下的电参数输入请求（电压、电流、功率因数）；返回 null 表示操作员取消、测试中止。
    /// </summary>
    public event Func<Task<ManualElectricInput?>>? RequestManualElectricInputAsync;

    /// <summary>
    /// 旧版启动电压偏差确认：实测与设定相差达到 VolDiffer 时触发，参数为差值（V）。
    /// 返回 true 继续测试，false 中止。未订阅时按无界面宿主处理为继续（仅记录日志）。
    /// </summary>
    public event Func<double, Task<bool>>? ConfirmVoltageMismatchAsync;

    /// <summary>
    /// 旧版上电失败确认：上电后实测电压 &lt; 1V 时触发，返回 true 重试读一次，false 中止。
    /// 未订阅时按中止处理。
    /// </summary>
    public event Func<Task<bool>>? ConfirmPowerOnRetryAsync;

    /// <summary>上电后等待电压稳定的时间；旧版为 2 秒。Mock 模式自动跳过以免拖慢测试。</summary>
    public TimeSpan PowerOnSettleDelay { get; set; } = TimeSpan.FromSeconds(2);

    public event Func<TestRecord, Task>? TestCompletedAsync;
    public event Action<string>? LogMessage;
    /// <summary>启动被守卫拒绝时触发，供宿主记录审计或补做提示。</summary>
    public event Action<StartCheckResult>? StartRejected;

    /// <summary>
    /// 运行 Journal：测试开始时落一条 Running，测量完成时落 ResultPending 快照，确认保存后删除。
    /// 由宿主注入；未注入（单测/无 UI 宿主）时引擎行为与原来一致。
    /// </summary>
    public ITestRunJournal? Journal { get; set; }

    public Func<string> GetCurrentBarcode { get; set; } = () => string.Empty;
    public Func<bool> IsUseBarcodeEnabled { get; set; } = () => false;

    /// <summary>
    /// 由宿主补充引擎无法直接获知的启动前置状态（例如待补存失败、配方校验阻塞）。
    /// 引擎先填好设备/供电/状态等字段，再由宿主覆写或补充。
    /// </summary>
    public Func<TestStartContext, TestStartContext>? AugmentStartContext { get; set; }

    /// <summary>
    /// 每次启动请求通过守卫前由宿主刷新启动上下文（例如当前操作员身份）。
    /// IO 启动按钮会在后台轮询线程触发，宿主实现必须线程安全且不得阻塞。
    /// </summary>
    public Action? PrepareStartRequest { get; set; }

    /// <summary>
    /// 测试序列作用域；由宿主注入，用于阻止自动重连打断采样。
    /// 带 CancellationToken：同步的 Wait() 会在 UI 线程上阻塞，测试被取消时也退不回来。
    /// </summary>
    public Func<CancellationToken, Task<IDisposable?>>? BeginTestScope { get; set; }

    /// <summary>
    /// 由 UI 层注入的资源查找。Core 不引用 WPF 资源；未注入时返回英文原文，
    /// 保证单测与无 UI 宿主的行为不变。
    /// </summary>
    public Func<string, string?>? Localize { get; set; }

    private string L(string key, string fallback) => Localize?.Invoke(key) ?? fallback;

    /// <summary>
    /// 等待/正式采样期间的电表读取入口：手动测试模式绝不访问电参数仪，
    /// 直接返回本轮测试人工输入的电参数（未输入时为 0，仅用于待机显示）。
    /// </summary>
    private Task<ElectricReading?> ReadElectricForSamplingAsync(CancellationToken ct)
        => ManualTestMode
            ? Task.FromResult<ElectricReading?>(_manualElectricReading ?? new ElectricReading(0, 0, 0, 0))
            : _electric.ReadAsync(ct);

    /// <summary>
    /// 关闭全部输出的等待上限。串口无应答、驱动内部死等、BSD 锁竞争都会让
    /// 「复位输出」这一步挂住整个停机流程（暂停监控、切页、退出都要等它），
    /// 而这一步的本质是「尽力关断 + 如实报告」，不能无限等。
    /// 超时按「未确认关闭」处理，让调用方走保持断电的安全分支。
    /// </summary>
    public TimeSpan OutputShutdownTimeout { get; set; } = TimeSpan.FromSeconds(2);

    public TestEngine(
        IIOController io,
        IPressureMeter pressure,
        IElectricMeter electric,
        ITempHumiSensor tempHumi,
        IPowerSupply? powerSupply = null,
        IAcPowerSource? acPowerSource = null,
        IEnumerable<ITestStep>? steps = null,
        ITestStartGuard? startGuard = null,
        IRpmMeter? rpmMeter = null)
    {
        _io = io;
        _pressure = pressure;
        _electric = electric;
        _tempHumi = tempHumi;
        _powerSupply = powerSupply;
        _acPowerSource = acPowerSource;
        _rpm = rpmMeter;
        _steps = BuildStepRegistry(steps);
        _startGuard = startGuard ?? new TestStartGuard(code => Localize?.Invoke(code));
        _supply = new SupplyController(powerSupply, acPowerSource, new AppRuntimeSettings());
    }

    /// <summary>当前已注册的步骤标识（含内置与宿主注入的扩展步骤）。</summary>
    public IReadOnlyCollection<string> RegisteredStepIds => _steps.Keys;

    /// <summary>
    /// 构造步骤注册表：先注册内置步骤，再由宿主注入的步骤按 StepId 覆盖或新增。
    /// 新增测试项目时只需实现 <see cref="ITestStep"/> 并通过构造参数传入，无需修改引擎主流程。
    /// </summary>
    private static Dictionary<string, ITestStep> BuildStepRegistry(IEnumerable<ITestStep>? extraSteps)
    {
        var registry = new Dictionary<string, ITestStep>(StringComparer.OrdinalIgnoreCase);

        void Register(ITestStep step)
        {
            ArgumentNullException.ThrowIfNull(step);
            if (string.IsNullOrWhiteSpace(step.StepId))
                throw new ArgumentException("Test step StepId must not be empty.", nameof(step));
            registry[step.StepId] = step;
        }

        Register(new OpenFlowTestStep());
        Register(new EfficiencyTestStep(TestSteps.Eta1));
        Register(new EfficiencyTestStep(TestSteps.Eta2));
        Register(new EfficiencyTestStep(TestSteps.Eta3));
        Register(new VacuumTestStep());
        Register(new LeakageTestStep());
        Register(new MotorSpeedTestStep());
        Register(new TemperatureRiseTestStep());

        if (extraSteps != null)
        {
            foreach (var step in extraSteps) Register(step);
        }

        return registry;
    }

    public void UpdateConfiguration(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile calibration)
    {
        TestConfigurationValidator.Validate(model, settings, calibration);

        // 测试正在跑时拒绝换配方：这些字段是执行过程中随取随用的，
        // 中途替换会让同一台产品的前段用旧限值、后段用新限值判定，
        // 而记录里只冻结了一份 SpecSnapshot，事后无法解释那次 NG 是怎么来的。
        // 保存配方/切换机型在测试期间本来就应该被界面挡住，这里再把契约落实。
        if (IsTesting)
            throw new TestConfigurationException(
                ConfigErrorCodes.EngineBusy,
                "The test engine is running; configuration cannot be replaced mid-test.");

        _model = model;
        _settings = settings;
        _testVoltage = settings.TestVoltage;
        _ioMap = IoChannelMapping.FromJson(settings.IoChannelMapJson);
        _calibration = calibration;
        Interlocked.Exchange(ref _startRequested, 0);
        _resetCurrentQualifiedAt = null;
        Publish(CurrentSnapshot with
        {
            StartBlockReason = string.Empty,
            StartBlockReasonCode = string.Empty
        });
        _supply = new SupplyController(_powerSupply, _acPowerSource, settings);
        _supply.ResetTelemetry();
        _supplyPlan = _supply.ResolvePlan(model);
        // 待机供电需按新配置重新建立（供电类型/电压/频率/限流或开关变化），由监控循环立即执行。
        _standbyConfigDirty = true;
        _standbyDetectQualifiedAt = null;
        _standbyClearQualifiedAt = null;
        if (_loopTask != null && !_loopTask.IsCompleted)
            WakeMonitor();
        _environmentQualityMonitor = CreateEnvironmentQualityMonitor();
    }

    /// <summary>
    /// 兼容旧调用的双档重载：统一标定系数后只采用第一套（第二套仅校验合法性）。
    /// 生产代码必须调用单套标定的 <see cref="UpdateConfiguration(VacuumModelSetting, AppRuntimeSettings, CalibrationProfile)"/>。
    /// </summary>
    public void UpdateConfiguration(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile calibration,
        CalibrationProfile legacySecondProfile)
    {
        // 兼容旧测试里的双档调用：第二套非法系数仍需报错，但生效系数只取第一套。
        if (legacySecondProfile != null && !ReferenceEquals(legacySecondProfile, calibration))
            TestConfigurationValidator.Validate(model, settings, calibration, legacySecondProfile);
        UpdateConfiguration(model, settings, calibration);
    }

    /// <summary>
    /// 操作员请求启动一次测试。所有启动入口必须先通过 <see cref="ITestStartGuard"/>；
    /// 连续点击只保留一次有效请求，被拒绝时发布明确原因。
    /// </summary>
    public void RequestStart()
    {
        if (Volatile.Read(ref _startRequested) == 1) return;

        // 授权多点校验之一：真正开测前再次执行完整校验（读文件 + 验签 + 机器码 + 时钟状态）。
        if (!LicenseGuard.Check(out MachineLicenseValidationResult licenseResult))
        {
            LogMessage?.Invoke($"[Start] {StartBlockCodes.LicenseInvalid}: {licenseResult.ReasonCode} {licenseResult.Message}");
            PublishRejection(StartCheckResult.Deny(StartBlockCodes.LicenseInvalid, licenseResult.Message));
            return;
        }

        // 所有入口（含后台 IO 启动按钮）都在此刷新启动上下文；宿主钩子失败不阻断启动判定。
        var prepare = PrepareStartRequest;
        if (prepare != null)
        {
            try
            {
                prepare();
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"[Start] PrepareStartRequest failed: {ex.Message}");
            }
        }

        var check = EvaluateStart();
        if (!check.Allowed)
        {
            PublishRejection(check);
            return;
        }

        if (Interlocked.CompareExchange(ref _startRequested, 1, 0) == 0)
        {
            Publish(CurrentSnapshot with
            {
                StartBlockReason = string.Empty,
                StartBlockReasonCode = string.Empty
            });
            // 无产品待机可以放慢到 500ms，但操作员点击「开始测试」（或按 F9）后必须立刻醒来开测，不能等满一个待机节拍。
            WakeMonitor();
        }
    }

    private void WakeMonitor()
    {
        if (_monitorWake.CurrentCount > 0) return;
        try
        {
            _monitorWake.Release();
        }
        catch (SemaphoreFullException)
        {
            // 已有唤醒信号在排队，无需重复。
        }
        catch (ObjectDisposedException)
        {
            // 引擎已释放，忽略迟到的唤醒。
        }
    }

    private TestStartContext BuildStartContext()
    {
        // 供电方案在这里重新解析一次：串口可能在配置载入之后才插上/掉线，
        // 启动判定必须看当下的硬件状态，而不是几秒前的快照。
        _supplyPlan = _supply.ResolvePlan(_model);

        bool manualMode = ManualTestMode;
        var context = new TestStartContext
        {
            Phase = CurrentSnapshot.Phase,
            IsTesting = IsTesting,
            EmergencyStopActive = IsEmergencyStopActive,
            ManualTestMode = manualMode,
            // 手动测试不读电表，也不要求电表连接（压力表与 IO 卡仍需在线）。
            DevicesConnected = _io.IsConnected && _pressure.IsConnected && (manualMode || _electric.IsConnected),
            IsLiveElectricAvailable = manualMode || CurrentSnapshot.IsLiveElectricAvailable != false,
            SupplyReady = _supplyPlan.IsAvailable,
            Model = _model,
            TestVoltage = _testVoltage,
            Calibration = _calibration,
            // 上一件产品是否已通过「低于复位阈值 + 连续稳定时间」完成复位，
            // 由监控循环维护；未完成时必须拒绝。
            PreviousUnitCleared = !_waitingPowerOffAfterTest,
            OutputsSafe = CurrentSnapshot.OutputsSafe != false,
            Barcode = GetCurrentBarcode(),
            BarcodeRequired = IsUseBarcodeEnabled()
        };
        return AugmentStartContext?.Invoke(context) ?? context;
    }

    private StartCheckResult EvaluateStart()
        => _startGuard.Evaluate(BuildStartContext());

    private void PublishRejection(StartCheckResult result, bool silent = false)
    {
        if (!silent)
        {
            LogMessage?.Invoke($"[Start] {result.ReasonCode}: {result.Message}");
            Publish(CurrentSnapshot with
            {
                StartBlockReason = result.Message,
                StartBlockReasonCode = result.ReasonCode
            });
        }
        StartRejected?.Invoke(result);
    }

    public void StartMonitor()
    {
        if (_loopTask != null && !_loopTask.IsCompleted) return;
        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => MonitorLoopAsync(_loopCts.Token));
        // IO 输入轮询独立于监控循环：测试序列运行期间监控循环阻塞在序列调用里，仍需按安全周期读取急停输入；
        // 待机时同一轮询也负责左手/右手启动按钮。
        StartIoInputWatcher();
    }

    /// <summary>
    /// 按当前语言重发待机提示。语言切换不会重新发布快照，若不刷新，
    /// 界面上会一直保留启动时语言下的 "Waiting Test ……"。
    /// </summary>
    public void RefreshLocalizedWaitingMessage()
    {
        if (CurrentSnapshot.Phase != TestPhase.WaitingStart) return;
        Publish(CurrentSnapshot with { StepMessage = L("StepWaitingTest", "Waiting Test ……") });
    }

    /// <summary>停止监控时等待后台任务退出的上限。</summary>
    private static readonly TimeSpan MonitorStopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 释放引擎持有的同步原语。宿主（App）目前是进程级单例、退出时由 OS 回收，
    /// 但实现这个接口后，将来把引擎做成可重建实例时不会静默漏掉 _sequenceGate。
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await StopMonitorAsync().ConfigureAwait(false);
        TestRunRawDataQueue? queue = _rawDataQueue;
        if (queue != null) await queue.DisposeAsync().ConfigureAwait(false);
        _monitorWake.Dispose();
        _sequenceGate.Dispose();
    }

    public async Task StopMonitorAsync()
    {
        // 先同时发出取消：监控循环与 IO 输入轮询都不能在停机过程中继续动作。
        CancelIoInputWatcher();
        if (_loopCts != null)
        {
            _loopCts.Cancel();
            if (_loopTask != null)
            {
                try
                {
                    // 测试流程可能正卡在「确认电压不符 / 等操作员输条码」的模态弹窗上，
                    // 那个 await 不响应取消令牌。无界等待会让停止监控（关机、切维护页、退出）
                    // 永远挂住——界面看起来死了，其实是等一个永远不会关的弹窗。
                    await _loopTask.WaitAsync(MonitorStopTimeout);
                }
                catch (OperationCanceledException) { }
                catch (TimeoutException)
                {
                    LogMessage?.Invoke(
                        $"[Monitor] Stop timed out after {MonitorStopTimeout.TotalSeconds:0}s; a confirmation dialog may still be open.");
                }
            }
            _loopCts.Dispose();
            _loopCts = null;
            _loopTask = null;
        }
        await StopIoInputWatcherAsync().ConfigureAwait(false);

        // 停止监控后不允许待机供电继续带电；关闭源输出并断开两路供电继电器。
        if (_standbySupplyActive && !IsTesting)
        {
            try
            {
                await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"[Standby] Failed to cut standby supply while stopping monitor: {ex.Message}");
            }
        }

        _redLightCts?.Cancel();
        if (_redLightTask != null)
        {
            try { await _redLightTask.WaitAsync(MonitorStopTimeout); }
            catch (OperationCanceledException) { }
            catch (TimeoutException)
            {
                LogMessage?.Invoke("[Monitor] Red-light timer did not finish in time; leaving it to cancel itself.");
            }
            _redLightTask = null;
        }
        _redLightCts?.Dispose();
        _redLightCts = null;
    }

    /// <summary>关机或切换到维护页时关闭全部输出；返回 false 表示硬件状态未确认安全。</summary>
    public async Task<bool> StopOutputsAsync(CancellationToken ct = default)
    {
        await _sequenceGate.WaitAsync(ct);
        try
        {
            MarkStandbySupplyInactive();
            _standbyConfigDirty = true;
            _redLightCts?.Cancel();
            bool safe = false;
            try
            {
                // 关断必须有上限：驱动卡死时不能把停机流程（暂停监控/切页/退出）一起拖住。
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(OutputShutdownTimeout);
                // 程控电源与 IO 输出都要关：先关电源输出，再切 IO 全部通道
                bool supplyOff = await _supply.TurnOffAsync(timeout.Token);
                bool ioOff = await _io.SetAllOffAsync(timeout.Token);
                safe = supplyOff && ioOff;
                if (!safe)
                    LogMessage?.Invoke("[IO] Failed to switch all outputs OFF; hardware safety state is unknown.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                LogMessage?.Invoke(
                    $"[IO] Switching all outputs OFF timed out after {OutputShutdownTimeout.TotalMilliseconds:0} ms; hardware safety state is unknown.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogMessage?.Invoke($"[IO] Failed to switch all outputs OFF: {ex.Message}");
            }

            await DeassertReleaseAsync(CancellationToken.None);
            Publish(CurrentSnapshot with
            {
                OutputsSafe = safe,
                ReleaseDecision = ReleaseDecision.Forbidden
            });
            return safe;
        }
        finally
        {
            _sequenceGate.Release();
        }
    }

    private void Publish(TestSnapshot snapshot)
    {
        TestSnapshot published;
        Action<TestSnapshot>[] handlers;
        lock (_publishGate)
        {
            published = PublishCore(snapshot);
            handlers = Volatile.Read(ref _snapshotUpdatedCache);
        }
        NotifySnapshotHandlers(published, handlers);
    }

    /// <summary>
    /// 急停状态变化时从最新的 <see cref="CurrentSnapshot"/> 重新发布一帧：
    /// 在发布锁内取快照，避免后台急停线程把测试序列刚写入的新状态覆盖成旧值。
    /// </summary>
    private void RepublishEmergencyStopState()
    {
        TestSnapshot published;
        Action<TestSnapshot>[] handlers;
        lock (_publishGate)
        {
            published = PublishCore(CurrentSnapshot with { });
            handlers = Volatile.Read(ref _snapshotUpdatedCache);
        }
        NotifySnapshotHandlers(published, handlers);
    }

    private TestSnapshot PublishCore(TestSnapshot snapshot)
    {
        // 调用方显式改了实时字段（采样、进入待机等）就以新值推进版本；
        // 否则（如只改 StartBlockReason）从最新实时状态补齐，避免把待机期间
        // 未逐拍写入 CurrentSnapshot 的旧电表值带回界面。
        bool liveExplicitlyChanged =
            !snapshot.LiveElectric.Equals(CurrentSnapshot.LiveElectric)
            || snapshot.LiveElectricUpdatedAt != CurrentSnapshot.LiveElectricUpdatedAt
            || snapshot.IsLiveElectricAvailable != CurrentSnapshot.IsLiveElectricAvailable
            || snapshot.LiveFlow != CurrentSnapshot.LiveFlow
            || snapshot.LiveVacuum != CurrentSnapshot.LiveVacuum;
        if (liveExplicitlyChanged)
        {
            _latestLiveElectric = snapshot.LiveElectric;
            _latestLiveUpdatedAt = snapshot.LiveElectricUpdatedAt;
            _latestLiveAvailable = snapshot.IsLiveElectricAvailable;
            _latestLiveFlow = snapshot.LiveFlow;
            _latestLiveVacuum = snapshot.LiveVacuum;
            Interlocked.Increment(ref _liveRevision);
        }

        // 结构快照携带发布时的实时版本号；界面据此丢弃比结构快照更旧的实时帧。
        // 急停状态以原子字段为准，任何一帧快照都必须带上当前真实值。
        long elapsedMs = snapshot.ElapsedMilliseconds;
        if (Volatile.Read(ref _isExecuting) != 0 && _currentTestStartedUtc != default)
            elapsedMs = (long)Math.Max(0, (DateTime.UtcNow - _currentTestStartedUtc).TotalMilliseconds);
        snapshot = snapshot with
        {
            LiveElectric = _latestLiveElectric,
            LiveElectricUpdatedAt = _latestLiveUpdatedAt,
            IsLiveElectricAvailable = _latestLiveAvailable,
            LiveFlow = _latestLiveFlow,
            LiveVacuum = _latestLiveVacuum,
            LiveRevision = Volatile.Read(ref _liveRevision),
            IsEmergencyStopActive = IsEmergencyStopActive,
            ElapsedMilliseconds = elapsedMs,
            StepTimings = BuildStepTimingsForSnapshot()
        };
        CurrentSnapshot = snapshot;
        return snapshot;
    }

    private void NotifySnapshotHandlers(TestSnapshot snapshot, Action<TestSnapshot>[] handlers)
    {
        for (int i = 0; i < handlers.Length; i++)
        {
            try
            {
                handlers[i](snapshot);
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Snapshot subscriber failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 发布高频实时信号：不复制 TestSnapshot 记录，只分配一个轻量值类型帧。
    /// 调用方保证实时量在单线程（监控循环）内按拍推进。
    /// <paramref name="notify"/> 为 false 时只更新内部最新读数与版本号（供结构快照补齐），
    /// 不通知 UI（页面隐藏/最小化时的非必要显示更新）。
    /// </summary>
    private void PublishLive(
        ElectricReading electric,
        DateTimeOffset? updatedAt,
        bool? isAvailable,
        int elapsedSeconds,
        bool notify = true)
        => PublishLive(electric, updatedAt, isAvailable, elapsedSeconds, null, null, notify);

    private void PublishLive(
        ElectricReading electric,
        DateTimeOffset? updatedAt,
        bool? isAvailable,
        int elapsedSeconds,
        double? flow,
        double? vacuum,
        bool notify = true)
    {
        _latestLiveElectric = electric;
        _latestLiveUpdatedAt = updatedAt;
        _latestLiveAvailable = isAvailable;
        _latestLiveFlow = flow;
        _latestLiveVacuum = vacuum;
        var live = new LiveSnapshot(
            electric, updatedAt, elapsedSeconds, isAvailable, Interlocked.Increment(ref _liveRevision),
            flow, vacuum);
        if (!notify) return;
        var handlers = Volatile.Read(ref _liveUpdatedCache);
        for (int i = 0; i < handlers.Length; i++)
        {
            try
            {
                handlers[i](live);
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Live subscriber failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 电表不可用：只有可用性真正翻转时才发布结构快照与实时帧；
    /// 持续不可用期间由退避重试驱动，不重复通知 UI 相同状态。
    /// </summary>
    private void PublishLiveUnavailable(bool allowLiveNotification)
    {
        if (CurrentSnapshot.IsLiveElectricAvailable == false) return;
        Publish(CurrentSnapshot with
        {
            LiveElectric = _latestLiveElectric,
            LiveElectricUpdatedAt = null,
            IsLiveElectricAvailable = false
        });
        PublishLive(
            _latestLiveElectric,
            null,
            false,
            CurrentSnapshot.ElapsedSeconds,
            allowLiveNotification);
    }

    /// <summary>
    /// 比较两次环境读数的展示/判定内容。SampledAt 每拍都会变，不能参与比较，
    /// 否则会退化成每 250ms 发布一次结构快照。
    /// </summary>
    private static bool EnvironmentContentEquals(in EnvironmentReading a, in EnvironmentReading b)
        => a.Temperature.Equals(b.Temperature)
           && a.Humidity.Equals(b.Humidity)
           && a.AtmosphericPressure.Equals(b.AtmosphericPressure)
           && a.Quality == b.Quality
           && a.FallbackReason == b.FallbackReason
           && a.FallbackFields == b.FallbackFields
           && a.Source == b.Source
           && a.MeetsRequirement == b.MeetsRequirement
           && a.Policy == b.Policy;

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        Publish(CurrentSnapshot with
        {
            Phase = TestPhase.WaitingStart,
            StepMessage = L("StepWaitingTest", "Waiting Test ……"),
            StepIndex = 0,
            TotalSteps = 0,
            StepProgress = 0,
            StepRemainingSeconds = 0,
            LiveElectricUpdatedAt = null,
            IsLiveElectricAvailable = null
        });

        // 待机监控：电表与环境两路并发读，环境量按配置的 2~5s 慢周期刷新并复用缓存。
        // 轮询周期按运行状态区分：
        //   无产品待机 250~500ms；检测到产品带电/等待上电 100~250ms；
        //   断电复位与 Unsafe 保持 ≤250ms（安全相关，不允许为了省 CPU 降频）；
        //   通信异常按 1s→2s→4s→5s 渐进退避，恢复后立即回到正常周期并补发最新实时帧。
        // 正式采样由配方/采样调度器驱动，不经过本循环。
        EnvironmentReading? cachedEnv = null;
        DateTimeOffset envFetchedAt = DateTimeOffset.MinValue;
        int electricFailures = 0;
        int loopFailures = 0;
        MonitorPollingOptions initialOptions = MonitorPolling;
        var errorLog = new MonitorErrorLogCoalescer(
            message => LogMessage?.Invoke(message),
            initialOptions.ErrorLogRepeatWindowMs);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                MonitorPollingOptions options = MonitorPolling;
                try
                {
                    // 先让待机供电与当前配方/全局开关/急停状态保持一致，再读电表做接入检测，
                    // 避免上一轮测试刚断电/切配方后读到旧供电状态下的 0A 误判。
                    await ReconcileStandbySupplyAsync(ct).ConfigureAwait(false);

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    int envRefreshMs = ResolveStandbyEnvironmentRefreshMs(options);
                    bool envDue = envFetchedAt == DateTimeOffset.MinValue
                                  || (now - envFetchedAt).TotalMilliseconds >= envRefreshMs;

                    var elecTask = CaptureDeviceReadAsync(() => ReadElectricForSamplingAsync(ct), ct);
                    Task<(EnvironmentReading Value, Exception? Error)> envTask = envDue
                        ? CaptureDeviceReadAsync(() => ReadEnvironmentSafeAsync(ct, errorLog), ct)
                        : Task.FromResult<(EnvironmentReading Value, Exception? Error)>(((EnvironmentReading)cachedEnv!, null));

                    // 两路都落定再处理失败，避免某一路异常时另一路串口读悬空、与下一拍叠在一起。
                    await Task.WhenAll(elecTask, envTask).ConfigureAwait(false);
                    var (rawElec, elecError) = await elecTask.ConfigureAwait(false);
                    var (freshEnv, envError) = await envTask.ConfigureAwait(false);

                    // 环境结果先处理：即使电表这一拍失败，成功的环境读数也缓存下来，避免每个退避拍重复读串口。
                    EnvironmentReading env;
                    if (envDue)
                    {
                        envFetchedAt = now;
                        if (envError == null)
                        {
                            cachedEnv = freshEnv;
                            env = freshEnv;
                            errorLog.Recover("environment", "Environment read recovered", now);
                        }
                        else
                        {
                            errorLog.Report("environment", $"Environment read failed: {envError.Message}", now);
                            env = cachedEnv ?? CurrentSnapshot.Environment;
                        }
                    }
                    else
                    {
                        env = cachedEnv ?? CurrentSnapshot.Environment;
                    }

                    if (elecError != null || rawElec is null)
                    {
                        if (elecError != null)
                            errorLog.Report("electric", $"Electric meter read failed: {elecError.Message}", now);
                        electricFailures = Math.Min(electricFailures + 1, 30);
                        PublishLiveUnavailable(IsLiveDisplayActive);
                        await DelayMonitorAsync(options.FailureBackoffMs(electricFailures), ct);
                        continue;
                    }

                    if (electricFailures > 0)
                    {
                        errorLog.Recover("electric", "Electric meter read recovered", now);
                        electricFailures = 0;
                    }
                    loopFailures = 0;
                    errorLog.Recover("monitor", "Monitor loop recovered", now);

                    var liveElec = rawElec.Value;
                    var liveUpdatedAt = now;

                    // 只有环境读数内容变化或电表可用性翻转才发布结构快照；
                    // 其余拍只发轻量实时帧，且状态无变化时不重复通知。
                    bool envChanged = !EnvironmentContentEquals(env, CurrentSnapshot.Environment);
                    bool availabilityChanged = CurrentSnapshot.IsLiveElectricAvailable != true;
                    if (envChanged || availabilityChanged)
                    {
                        Publish(CurrentSnapshot with
                        {
                            LiveElectric = liveElec,
                            Environment = env,
                            LiveElectricUpdatedAt = liveUpdatedAt,
                            IsLiveElectricAvailable = true
                        });
                    }

                    bool displayActive = IsLiveDisplayActive;
                    long nowTick = Environment.TickCount64;
                    bool forcePublish = Interlocked.Exchange(ref _forceLivePublish, 0) == 1;
                    bool notifyLive = displayActive
                        && (forcePublish || _lastLiveNotifyTick == 0
                            || nowTick - _lastLiveNotifyTick >= options.DisplayIntervalMs);
                    PublishLive(liveElec, liveUpdatedAt, true, CurrentSnapshot.ElapsedSeconds, notifyLive);
                    if (notifyLive) _lastLiveNotifyTick = nowTick;

                    if (CurrentSnapshot.Phase == TestPhase.Unsafe)
                    {
                        await DelayMonitorAsync(options.SafetyIntervalMs, ct);
                        continue;
                    }

                    // 断电复位判据随配方走，并要求电流连续稳定达到 StartCurrentHoldMs，
                    // 避免上一次残留电流抖动一次就放行下一台测试。
                    // 这里的轮询周期钳制在 ≤250ms，保证断电检测不被降频拖慢。
                    if (_waitingPowerOffAfterTest)
                    {
                        // 手动测试模式没有实时电流可判断断电复位：测完后不等待电流下降，
                        // 与旧版 StopTest 后立即允许下一台一致；仍保留提示停留（_holdMessageUntilUtc）。
                        if (ManualTestMode || liveElec.Current <= _model.PowerOffResetCurrentA)
                        {
                            _resetCurrentQualifiedAt ??= now;
                            if (now - _resetCurrentQualifiedAt.Value
                                >= TimeSpan.FromMilliseconds(Math.Max(0, _model.StartCurrentHoldMs)))
                            {
                                _waitingPowerOffAfterTest = false;
                                _resetCurrentQualifiedAt = null;
                                // 上一台已确认断电/拔出：重新布防待机接入检测，等待下一台插入。
                                _standbyDetectionArmed = true;
                                _standbyDetectQualifiedAt = null;
                                _standbyClearQualifiedAt = null;
                                if (DateTime.UtcNow >= _holdMessageUntilUtc)
                                {
                                    Publish(CurrentSnapshot with { Phase = TestPhase.WaitingStart, StepMessage = L("StepWaitingTest", "Waiting Test ……"), StepIndex = 0, TotalSteps = 0, StepProgress = 0, StepRemainingSeconds = 0, IsWaitingPowerOff = false });
                                }
                                else
                                {
                                    Publish(CurrentSnapshot with { IsWaitingPowerOff = false });
                                }
                                // 断电复位刚确认：立刻进入下一拍开始检测插入，不再白等一个断电复位轮询周期。
                                continue;
                            }
                            else if (!CurrentSnapshot.IsWaitingPowerOff)
                            {
                                Publish(CurrentSnapshot with { IsWaitingPowerOff = true });
                            }
                        }
                        else
                        {
                            _resetCurrentQualifiedAt = null;
                            if (!CurrentSnapshot.IsWaitingPowerOff)
                                Publish(CurrentSnapshot with { IsWaitingPowerOff = true });
                        }
                        // 安全轮询周期保持 ≤250ms；若保持时间短于轮询周期，下一拍只等到刚好满足 StartCurrentHoldMs。
                        int powerOffDelayMs = options.PowerOffResetIntervalMs;
                        if (_resetCurrentQualifiedAt is { } qualifiedAt)
                        {
                            double holdMs = Math.Max(0, _model.StartCurrentHoldMs);
                            double remainingMs = holdMs - (now - qualifiedAt).TotalMilliseconds;
                            if (remainingMs > 0)
                                powerOffDelayMs = Math.Min(powerOffDelayMs, Math.Max(1, (int)Math.Ceiling(remainingMs)));
                        }
                        await DelayMonitorAsync(powerOffDelayMs, ct);
                        continue;
                    }

                    if (CurrentSnapshot.Phase == TestPhase.Failed
                        && DateTime.UtcNow >= _holdMessageUntilUtc
                        && (ManualTestMode || liveElec.Current < _model.PowerOffResetCurrentA))
                    {
                        Publish(CurrentSnapshot with { Phase = TestPhase.WaitingStart, StepMessage = L("StepWaitingTest", "Waiting Test ……"), StepIndex = 0, TotalSteps = 0, StepProgress = 0, StepRemainingSeconds = 0 });
                    }

                    // 待机接入检测：检测到产品接入时置 _startRequested，由下方统一启动入口走守卫并执行完整流程。
                    EvaluateStandbyProductDetection(liveElec, now);

                    // 手动启动：请求标志只消费一次，执行前再通过统一守卫复核（防止排队期间状态变化）
                    if (Interlocked.Exchange(ref _startRequested, 0) == 1)
                    {
                        var manualCheck = EvaluateStart();
                        if (!manualCheck.Allowed)
                        {
                            PublishRejection(manualCheck);
                            await DelayMonitorAsync(options.WaitingPowerOnIntervalMs, ct);
                            continue;
                        }

                        // 测试序列使用与监控循环联动的独立令牌：急停只取消当前测试，
                        // 监控循环继续运行，以便继续显示状态并在急停复位后允许重新开测。
                        using var testCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        lock (_activeTestGate)
                            _activeTestCts = testCts;
                        try
                        {
                            // 先登记再检查：急停线程要么看到已登记的令牌并取消它，
                            // 要么这里能看到 IsEmergencyStopActive，二者必居其一，不会漏掉启动瞬间的急停。
                            if (IsEmergencyStopActive)
                            {
                                PublishRejection(StartCheckResult.Deny(
                                    StartBlockCodes.EmergencyStop,
                                    L(StartBlockCodes.EmergencyStop,
                                        "The emergency stop is pressed. Clear the fault and reset the emergency stop button before starting a test.")));
                            }
                            else
                            {
                                // 手动测试模式与旧版一致：不自动上电、也不依赖电表电流做断电复位等待；
                                // 复位分支会在下一拍按「无实时电流」直接放行，测完可开始下一台。
                                _waitingPowerOffAfterTest = true;
                                Publish(CurrentSnapshot with
                                {
                                    StartBlockReason = string.Empty,
                                    StartBlockReasonCode = string.Empty
                                });
                                await RunSingleTestSequenceAsync(liveElec, env, testCts.Token);
                            }
                        }
                        catch (OperationCanceledException) when (testCts.IsCancellationRequested && !ct.IsCancellationRequested)
                        {
                            // 急停恰好发生在进入测试序列之前：没有任何输出被驱动，按急停中止收口。
                            _waitingPowerOffAfterTest = false;
                            await AbortTestAsync(
                                L("ErrEmergencyStop", "Emergency stop pressed - test stopped, outputs reset"),
                                CancellationToken.None);
                        }
                        finally
                        {
                            lock (_activeTestGate)
                            {
                                if (ReferenceEquals(_activeTestCts, testCts))
                                    _activeTestCts = null;
                            }
                        }
                        // 测试序列已返回：不再先睡一个轮询周期，立刻回到循环顶部读电表判断是否已拔出并重新布防，
                        // 缩短「拔电→布防→插下一台→再启动」的空窗。
                        continue;
                    }

                    int standbyDelayMs = ResolveStandbyPollIntervalMs(options, liveElec);
                    // 插入电流已确认但还没满 StartCurrentHoldMs：下一拍只等到刚好满足保持时间，避免轮询粒度带来的额外等待。
                    if (_standbyDetectQualifiedAt is { } standbyQualifiedAt)
                    {
                        double holdMs = Math.Max(0, _model.StartCurrentHoldMs);
                        double remainingMs = holdMs - (DateTimeOffset.UtcNow - standbyQualifiedAt).TotalMilliseconds;
                        if (remainingMs > 0)
                            standbyDelayMs = Math.Min(standbyDelayMs, Math.Max(1, (int)Math.Ceiling(remainingMs)));
                    }
                    await DelayMonitorAsync(standbyDelayMs, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    MonitorPollingOptions current = MonitorPolling;
                    loopFailures = Math.Min(loopFailures + 1, 30);
                    errorLog.Report("monitor", $"MonitorLoop error: {ex.Message}", DateTimeOffset.UtcNow);
                    try
                    {
                        await DelayMonitorAsync(current.FailureBackoffMs(loopFailures), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            errorLog.Flush();
        }
    }

    private async Task DelayMonitorAsync(int delayMs, CancellationToken ct)
    {
        if (delayMs < 1) delayMs = 1;
        await _monitorWake.WaitAsync(delayMs, ct).ConfigureAwait(false);
    }

    private int ResolveStandbyPollIntervalMs(MonitorPollingOptions options, in ElectricReading liveElec)
    {
        MonitorPollingState state;
        if (_waitingPowerOffAfterTest || CurrentSnapshot.IsWaitingPowerOff)
        {
            state = MonitorPollingState.PowerOffReset;
        }
        else if (_settings.EnableStandbyProductDetection
                 && _standbySupplyActive
                 && _standbyDetectionArmed
                 && CurrentSnapshot.Phase == TestPhase.WaitingStart)
        {
            // 待机接入自动开测已布防且待机供电保持中：产品随时可能插入，按「等待上电」快周期轮询（默认 200ms），
            // 不再用无产品待机的 500ms 慢周期拖慢插入检测。
            state = MonitorPollingState.WaitingPowerOn;
        }
        else
        {
            double resetCurrent = _model.PowerOffResetCurrentA;
            state = double.IsFinite(resetCurrent) && resetCurrent >= 0 && liveElec.Current > resetCurrent
                ? MonitorPollingState.WaitingPowerOn
                : MonitorPollingState.Standby;
        }
        return options.ResolveIntervalMs(state);
    }
}
