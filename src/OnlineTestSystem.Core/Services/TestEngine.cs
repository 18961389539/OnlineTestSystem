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

    private readonly IIOController _io;
    private readonly IPressureMeter _pressure;
    private readonly IElectricMeter _electric;
    private readonly ITempHumiSensor _tempHumi;
    private readonly IPowerSupply? _powerSupply;
    private readonly IAcPowerSource? _acPowerSource;
    private SupplyController _supply;

    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _redLightCts;
    private Task? _loopTask;
    private Task? _redLightTask;
    private readonly SemaphoreSlim _sequenceGate = new(1, 1);
    private int _isExecuting;

    private VacuumModelSetting _model = new();
    private AppRuntimeSettings _settings = new();
    private IoChannelMapping _ioMap = IoChannelMapping.Default;
    private CalibrationProfile _amend3a = new() { ProfileKey = "Amend3a", StandardVoltage = 220 };
    private CalibrationProfile _amend3b = new() { ProfileKey = "Amend3b", StandardVoltage = 120 };

    private bool _voltageMismatchConfirmed;
    private bool _waitingPowerOffAfterTest;
    private int _startRequested;
    private int _stepIndex;
    private int _totalSteps;
    private DateTime _holdMessageUntilUtc = DateTime.MinValue;

    /// <summary>最近一次采样失败的原因，供调用方给出可区分的中止提示（避免只显示笼统的 Sample Error）。</summary>
    private string? _lastSampleFailure;

    public TestSnapshot CurrentSnapshot { get; private set; } = new();

    /// <summary>测试流程是否正在跑：自动重连必须避开这段窗口，否则会打断采样。</summary>
    public bool IsTesting => Volatile.Read(ref _isExecuting) != 0;

    public event Action<TestSnapshot>? SnapshotUpdated;
    public event Func<double, Task<bool>>? ConfirmVoltageMismatchAsync;
    public event Func<Task<string?>>? RequestBarcodeAsync;
    public event Func<TestRecord, Task>? TestCompletedAsync;
    public event Action<string>? LogMessage;

    public Func<string> GetCurrentBarcode { get; set; } = () => string.Empty;
    public Func<bool> IsUseBarcodeEnabled { get; set; } = () => false;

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
        IAcPowerSource? acPowerSource = null)
    {
        _io = io;
        _pressure = pressure;
        _electric = electric;
        _tempHumi = tempHumi;
        _powerSupply = powerSupply;
        _acPowerSource = acPowerSource;
        _supply = new SupplyController(io, powerSupply, acPowerSource, IoChannelMapping.Default, new AppRuntimeSettings());
    }

    public void UpdateConfiguration(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b)
    {
        TestConfigurationValidator.Validate(model, settings, amend3a, amend3b);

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
        _ioMap = IoChannelMapping.FromJson(settings.IoChannelMapJson);
        _amend3a = amend3a;
        _amend3b = amend3b;
        _voltageMismatchConfirmed = false;
        Interlocked.Exchange(ref _startRequested, 0);
        _supply = new SupplyController(_io, _powerSupply, _acPowerSource, _ioMap, settings);
        _supply.ResetTelemetry();
    }

    /// <summary>
    /// 请求启动一次测试。程控供电模式下产品在开测前不带电，无法靠电流触发，
    /// 由操作员通过界面/快捷键调用；继电器模式忽略该请求（仍按电流自动触发）。
    /// </summary>
    public void RequestStart() => Interlocked.Exchange(ref _startRequested, 1);

    public void StartMonitor()
    {
        if (_loopTask != null && !_loopTask.IsCompleted) return;
        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => MonitorLoopAsync(_loopCts.Token));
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
        _sequenceGate.Dispose();
    }

    public async Task StopMonitorAsync()
    {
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

            Publish(CurrentSnapshot with { OutputsSafe = safe });
            return safe;
        }
        finally
        {
            _sequenceGate.Release();
        }
    }

    private void Publish(TestSnapshot snapshot)
    {
        CurrentSnapshot = snapshot;
        foreach (Action<TestSnapshot> handler in SnapshotUpdated?.GetInvocationList()
                     .Cast<Action<TestSnapshot>>() ?? Array.Empty<Action<TestSnapshot>>())
        {
            try
            {
                handler(snapshot);
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Snapshot subscriber failed: {ex.Message}");
            }
        }
    }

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

        while (!ct.IsCancellationRequested)
        {
            try
            {
                ElectricReading? rawElec;
                try
                {
                    rawElec = await _electric.ReadAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogMessage?.Invoke($"Electric meter read failed: {ex.Message}");
                    Publish(CurrentSnapshot with { IsLiveElectricAvailable = false });
                    await Task.Delay(300, ct);
                    continue;
                }

                var env = await ReadEnvironmentSafeAsync(ct);

                if (rawElec is null)
                {
                    Publish(CurrentSnapshot with { IsLiveElectricAvailable = false });
                    await Task.Delay(300, ct);
                    continue;
                }

                var scaledElec = ScaleDcElectric(rawElec.Value);

                Publish(CurrentSnapshot with
                {
                    LiveElectric = scaledElec,
                    Environment = env,
                    LiveElectricUpdatedAt = DateTimeOffset.UtcNow,
                    IsLiveElectricAvailable = true
                });

                if (CurrentSnapshot.Phase == TestPhase.Unsafe)
                {
                    await Task.Delay(250, ct);
                    continue;
                }

                if (_waitingPowerOffAfterTest)
                {
                    if (scaledElec.Current <= 0.05)
                    {
                        _waitingPowerOffAfterTest = false;
                        _voltageMismatchConfirmed = false;
                        if (DateTime.UtcNow >= _holdMessageUntilUtc)
                        {
                            Publish(CurrentSnapshot with { Phase = TestPhase.WaitingStart, StepMessage = L("StepWaitingTest", "Waiting Test ……"), StepIndex = 0, TotalSteps = 0, StepProgress = 0, StepRemainingSeconds = 0, IsWaitingPowerOff = false });
                        }
                        else
                        {
                            Publish(CurrentSnapshot with { IsWaitingPowerOff = false });
                        }
                    }
                    else if (!CurrentSnapshot.IsWaitingPowerOff)
                    {
                        Publish(CurrentSnapshot with { IsWaitingPowerOff = true });
                    }
                    await Task.Delay(250, ct);
                    continue;
                }

                if (CurrentSnapshot.Phase == TestPhase.Failed && DateTime.UtcNow >= _holdMessageUntilUtc && scaledElec.Current < 0.4)
                {
                    Publish(CurrentSnapshot with { Phase = TestPhase.WaitingStart, StepMessage = L("StepWaitingTest", "Waiting Test ……"), StepIndex = 0, TotalSteps = 0, StepProgress = 0, StepRemainingSeconds = 0 });
                }

                // 程控供电模式：产品在开测前不带电，无法靠电流触发；操作员请求后由引擎按配方上电执行
                if (Interlocked.Exchange(ref _startRequested, 0) == 1)
                {
                    if (_supply.IsProgrammableMode(_model)
                        && CurrentSnapshot.Phase == TestPhase.WaitingStart
                        && !_waitingPowerOffAfterTest)
                    {
                        _waitingPowerOffAfterTest = true;
                        await RunSingleTestSequenceAsync(scaledElec, env, ct);
                        await Task.Delay(250, ct);
                        continue;
                    }
                }

                // 电流 >= 0.4A 自动触发测试（与 frmMain.TimerElec_Timer 一致）
                if (scaledElec.Current >= 0.4)
                {
                    if (rawElec.Value.Voltage > _model.DcVoltageThreshold)
                    {
                        double diff = Math.Abs(scaledElec.Voltage - _model.EffectiveTestVoltage);
                        if (diff >= 10 && !_voltageMismatchConfirmed && ConfirmVoltageMismatchAsync != null)
                        {
                            bool ok = await ConfirmVoltageMismatchAsync(diff);
                            if (!ok)
                            {
                                _waitingPowerOffAfterTest = true;
                                Publish(CurrentSnapshot with
                                {
                                    Phase = TestPhase.WaitingStart,
                                    StepMessage = L("StepVoltageMismatch", "Voltage mismatch - please power off")
                                });
                                await Task.Delay(500, ct);
                                continue;
                            }
                            _voltageMismatchConfirmed = true;
                        }
                    }

                    // 一旦产品带电触发测试，任何失败都必须锁存到确认断电。
                    // 不能等流程正常返回后才设置，否则采样期间抛异常会立即重新进入。
                    _waitingPowerOffAfterTest = true;
                    await RunSingleTestSequenceAsync(scaledElec, env, ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"MonitorLoop error: {ex.Message}");
                await Task.Delay(500, ct);
            }

            await Task.Delay(250, ct);
        }
    }
}
