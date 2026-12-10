using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

public sealed class TestEngine
{
    private readonly IIOController _io;
    private readonly IPressureMeter _pressure;
    private readonly IElectricMeter _electric;
    private readonly ITempHumiSensor _tempHumi;

    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _redLightCts;
    private Task? _loopTask;
    private Task? _redLightTask;
    private readonly SemaphoreSlim _sequenceGate = new(1, 1);
    private int _isExecuting;

    private VacuumModelSetting _model = new();
    private AppRuntimeSettings _settings = new();
    private CalibrationProfile _amend3a = new() { ProfileKey = "Amend3a", StandardVoltage = 220 };
    private CalibrationProfile _amend3b = new() { ProfileKey = "Amend3b", StandardVoltage = 120 };

    private bool _voltageMismatchConfirmed;
    private bool _waitingPowerOffAfterTest;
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

    /// <summary>测试序列作用域；由宿主注入，用于阻止自动重连打断采样。</summary>
    public Func<IDisposable?>? BeginTestScope { get; set; }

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
        ITempHumiSensor tempHumi)
    {
        _io = io;
        _pressure = pressure;
        _electric = electric;
        _tempHumi = tempHumi;
    }

    public void UpdateConfiguration(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b)
    {
        TestConfigurationValidator.Validate(model, settings, amend3a, amend3b);
        _model = model;
        _settings = settings;
        _amend3a = amend3a;
        _amend3b = amend3b;
        _voltageMismatchConfirmed = false;
    }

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

    public async Task StopMonitorAsync()
    {
        if (_loopCts != null)
        {
            _loopCts.Cancel();
            if (_loopTask != null)
            {
                try { await _loopTask; } catch (OperationCanceledException) { }
            }
            _loopCts.Dispose();
            _loopCts = null;
            _loopTask = null;
        }

        _redLightCts?.Cancel();
        if (_redLightTask != null)
        {
            try { await _redLightTask; } catch (OperationCanceledException) { }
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
                safe = await _io.SetAllOffAsync(timeout.Token);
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

                // 电流 >= 0.4A 自动触发测试（与 frmMain.TimerElec_Timer 一致）
                if (scaledElec.Current >= 0.4)
                {
                    if (rawElec.Value.Voltage > _model.DcVoltageThreshold)
                    {
                        double diff = Math.Abs(scaledElec.Voltage - _model.RotateVol);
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

    private ElectricReading ScaleDcElectric(ElectricReading raw)
    {
        if (raw.Voltage > 0 && raw.Voltage < _model.DcVoltageThreshold)
        {
            return raw with
            {
                Voltage = raw.Voltage * _model.DcSeriesMultiplier,
                Power = raw.Power * _model.DcSeriesMultiplier
            };
        }
        return raw;
    }

    private async Task<EnvironmentReading> ReadEnvironmentSafeAsync(CancellationToken ct)
    {
        if (_settings.EnableTempHumiSensor && _tempHumi.IsConnected)
        {
            EnvironmentReading? reading = null;
            try
            {
                reading = await _tempHumi.ReadAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"Environment sensor read failed; using configured defaults: {ex.Message}");
            }

            if (reading.HasValue)
            {
                if (reading.Value.Quality == EnvironmentDataQuality.Invalid)
                {
                    return new EnvironmentReading(
                        _settings.DefaultTempC,
                        _settings.DefaultHumidityRh,
                        _settings.DefaultPressureKpa,
                        "Default",
                        EnvironmentDataQuality.Default,
                        "Temperature,Humidity,Pressure");
                }

                bool validTemperature = double.IsFinite(reading.Value.Temperature)
                                        && reading.Value.Temperature is >= 5 and <= 35;
                bool validHumidity = double.IsFinite(reading.Value.Humidity)
                                     && reading.Value.Humidity is >= 10 and <= 80;
                bool validPressure = double.IsFinite(reading.Value.AtmosphericPressure)
                                     && reading.Value.AtmosphericPressure is > 95 and < 107;
                double t = validTemperature ? reading.Value.Temperature : _settings.DefaultTempC;
                double h = validHumidity ? reading.Value.Humidity : _settings.DefaultHumidityRh;
                double p = validPressure ? reading.Value.AtmosphericPressure : _settings.DefaultPressureKpa;
                var fallbackFields = new List<string>(3);
                if (!validTemperature) fallbackFields.Add("Temperature");
                if (!validHumidity) fallbackFields.Add("Humidity");
                if (!validPressure) fallbackFields.Add("Pressure");
                string source = string.IsNullOrWhiteSpace(reading.Value.Source) ? "Sensor" : reading.Value.Source;
                if (fallbackFields.Count == 3)
                    return new EnvironmentReading(
                        t, h, p, "Default", EnvironmentDataQuality.Default, string.Join(',', fallbackFields));
                if (fallbackFields.Count > 0)
                    return new EnvironmentReading(
                        t, h, p, "Mixed", EnvironmentDataQuality.Mixed, string.Join(',', fallbackFields));

                var quality = string.Equals(source, "Mock", StringComparison.OrdinalIgnoreCase)
                    ? EnvironmentDataQuality.Mock
                    : EnvironmentDataQuality.Measured;
                return new EnvironmentReading(t, h, p, source, quality);
            }
        }
        return new EnvironmentReading(
            _settings.DefaultTempC,
            _settings.DefaultHumidityRh,
            _settings.DefaultPressureKpa,
            "Default",
            EnvironmentDataQuality.Default,
            "Temperature,Humidity,Pressure");
    }

    /// <summary>
    /// 解析本次测试使用的标定档。
    /// 配方显式绑定（<see cref="VacuumModelSetting.CalibrationProfileKey"/> 非空）时以配方为准，
    /// 这样同一工位切换机型不会再因为实测电压落在 150V 两侧而自动换成另一套系数；
    /// 绑定为空时沿用历史行为——按实测电压自动选档（&gt;150V → Amend3a，≤150V → Amend3b）。
    /// </summary>
    private CalibrationProfile ResolveCalibrationProfile(double testVolt)
    {
        var key = _model.CalibrationProfileKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (string.Equals(_amend3a.ProfileKey, key, StringComparison.OrdinalIgnoreCase))
                return _amend3a;
            if (string.Equals(_amend3b.ProfileKey, key, StringComparison.OrdinalIgnoreCase))
                return _amend3b;

            throw new TestConfigurationException(
                "CfgErrProfileNotFound",
                $"Calibration profile '{key}' is missing for model '{_model.ModelName}'.",
                _model.ModelName, key);
        }
        return AirParaCalculator.SelectCalibrationProfile(testVolt, _amend3a, _amend3b);
    }

    public async Task<TestRecord?> RunSingleTestSequenceAsync(
        ElectricReading initialElec,
        EnvironmentReading env,
        CancellationToken ct)
    {
        await _sequenceGate.WaitAsync(ct);
        Interlocked.Exchange(ref _isExecuting, 1);
        IDisposable? testScope = null;
        try
        {
            testScope = BeginTestScope?.Invoke();
            bool useBarcode = IsUseBarcodeEnabled();
            string barcodeAtStart = GetCurrentBarcode()?.Trim() ?? string.Empty;
            var recId = TestRecordId.Create();
            var startedAt = DateTime.UtcNow;
            _lastSampleFailure = null;
            _stepIndex = 0;
            // 步数由「顺序表 ∩ 启用开关」算出来，与下面的执行循环同源。
            // 之前这里又手写了一遍五个开关，新增/调整步骤时极易与 IsStepEnabled 分叉。
            _totalSteps = _model.EffectiveStepOrder.Count(_model.IsStepEnabled);

            if (_totalSteps == 0)
            {
                _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
                Publish(CurrentSnapshot with
                {
                    Phase = TestPhase.Failed,
                    OverallStatus = JudgementStatus.NotTested,
                    StepMessage = L("ErrNoTestSteps", "No test steps are enabled - Test Aborted"),
                    StepIndex = 0,
                    TotalSteps = 0,
                    StepProgress = 0,
                    StepRemainingSeconds = 0
                });
                return null;
            }

            var calib = ResolveCalibrationProfile(initialElec.Voltage);

            var snap = new TestSnapshot
            {
                Phase = TestPhase.StartingStep,
                StepMessage = L("StepTesting", "Testing..."),
                ElapsedSeconds = 0,
                StepIndex = 0,
                TotalSteps = _totalSteps,
                IsWaitingPowerOff = false,
                LiveElectric = initialElec,
                Environment = env
            };
            Publish(snap);

            if (!await InitCylindersAsync(ct))
            {
                await AbortTestAsync(L("ErrCylinderInit", "Cylinder Init Error - Test Fail"), ct);
                return null;
            }

            var record = new TestRecord
            {
                RecId = recId,
                ModelName = _model.ModelName,
                LineNum = _model.LineNum,
                Unit = _model.UnitIsLiterPerSec ? "L/s" : "m³/min",
                AddTime = DateTime.Now,
                // 测试条件与规格随记录冻结：报告要能自证，参数后来改了也不影响历史判定
                EnvTempC = env.Temperature,
                EnvHumiRh = env.Humidity,
                EnvPressureKpa = env.AtmosphericPressure,
                SpecSnapshotJson = SpecSnapshot.From(_model, calib, env).ToJson()
            };

            // 顺序可配（v3.4）：按配方的 EffectiveStepOrder 依次执行，未启用的步骤跳过。
            // 每个步骤开头都会显式设置继电器通道，因此任意顺序都不会留下上一阶段的气路状态。
            var state = new TestRunState
            {
                Record = record,
                Calibration = calib,
                Environment = env,
                StartedAt = startedAt,
                Snapshot = snap
            };

            foreach (var step in _model.EffectiveStepOrder)
            {
                if (!_model.IsStepEnabled(step)) continue;

                bool stepOk = step switch
                {
                    TestSteps.Open => await RunOpenStepAsync(state, ct),
                    TestSteps.Vac => await RunVacuumStepAsync(state, ct),
                    _ => await RunEfficiencyStepAsync(state, step, ct)
                };
                if (!stepOk) return null;
            }

            snap = state.Snapshot;
            var judgements = state.Judgements;
            double exportP = state.ExportP, exportEta = state.ExportEta;
            string exportStep = state.ExportStep;

            // 总判定改为「任一判定项 NG 即 NG」：v3 起每个步骤按自己的限值判六项，
            // 只看六个汇总字段会漏掉效率 2 的功率超差这类情况。
            bool isNg = judgements.Any(j => j.IsNg);

            var overall = isNg ? JudgementStatus.Ng : JudgementStatus.Ok;
            record.ExportP = Math.Round(exportP, 2);
            record.ExportEta = Math.Round(exportEta, 2).ToString("0.##");
            record.TestValue = isNg ? "NG" : "OK";

            if (isNg)
            {
                _redLightCts?.Cancel();
                _redLightCts?.Dispose();
                _redLightCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                // 指示灯失败只记日志：此刻测量已完成、记录有效，不能因为灯没亮就丢弃结果
                await TrySetChannelAsync(3, true, ct);
                await TrySetChannelAsync(4, false, ct);
                _redLightTask = TurnOffRedLightAfterDelayAsync(_model.NgTime, _redLightCts.Token);
            }
            else
            {
                await TrySetChannelAsync(3, false, ct);
                await TrySetChannelAsync(4, true, ct);
            }

            string sn = barcodeAtStart;
            if (useBarcode)
            {
                while (string.IsNullOrEmpty(sn))
                {
                    if (RequestBarcodeAsync == null)
                    {
                        await AbortTestAsync(
                            L("StepBarcodeRequired", "Barcode Required - Not Saved"),
                            ct);
                        return null;
                    }

                    var prompted = await RequestBarcodeAsync();
                    if (prompted == null)
                    {
                        await AbortTestAsync(
                            L("StepBarcodeCancelled", "Barcode Cancelled - Not Saved"),
                            ct);
                        return null;
                    }
                    sn = prompted.Trim();
                }
            }
            record.Sn = useBarcode ? sn : recId;

            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.Finalizing,
                OverallStatus = overall,
                StepMessage = isNg
                    ? L("StepTestNg", "Test NG,Please Retest")
                    : L("StepTestFinish", "Test Finish")
            });

            if (TestCompletedAsync != null)
            {
                foreach (Func<TestRecord, Task> handler in TestCompletedAsync.GetInvocationList()
                             .Cast<Func<TestRecord, Task>>())
                {
                    try
                    {
                        await handler(record);
                    }
                    catch (Exception ex)
                    {
                        LogMessage?.Invoke($"Result persistence callback failed: {ex.Message}");
                    }
                }
            }

            Publish(CurrentSnapshot with { Phase = TestPhase.Completed, IsWaitingPowerOff = false });
            return record;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrTestCancelled", "Test cancelled - outputs reset"),
                CancellationToken.None);
            return null;
        }
        catch (TestConfigurationException ex)
        {
            // 配方/标定档在开测这一刻被判不合规（例如绑定档名在标定页被改名）。
            // 策略是 fail-fast：宁可不测，也不能用错系数算出 OK/NG —— 那是静默错数据。
            // 但提示必须能让现场行动，所以单独走一条文案，不并进“测试序列失败”。
            LogMessage?.Invoke($"Recipe configuration rejected: {ex.Message}");
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrConfigRejected", "Recipe configuration is invalid - test aborted"),
                CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"Test sequence failed: {ex}");
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrTestSequence", "Test sequence failed - outputs reset"),
                CancellationToken.None);
            return null;
        }
        finally
        {
            testScope?.Dispose();
            Interlocked.Exchange(ref _isExecuting, 0);
            _sequenceGate.Release();
        }
    }

    /// <summary>
    /// 一次测试序列的共享状态。步骤顺序可配之后，五个步骤不再是一段顺序代码，
    /// 而是被分发器逐个调用，因此这些值必须有个共同载体。
    /// </summary>
    private sealed class TestRunState
    {
        public required TestRecord Record { get; init; }
        public required CalibrationProfile Calibration { get; init; }
        public required EnvironmentReading Environment { get; init; }
        public required DateTime StartedAt { get; init; }
        public required TestSnapshot Snapshot { get; set; }

        public List<StepJudgement> Judgements { get; } = new();

        /// <summary>效率档中吸入功率最大的一次（界面「吸入功率/效率」显示的就是它）。</summary>
        public double ExportP { get; set; }
        public double ExportEta { get; set; }
        public string ExportStep { get; set; } = string.Empty;
    }

    /// <summary>
    /// 按步骤设置继电器通道。顺序可配之后这里必须显式穷举每一步的气路组合，
    /// 不能依赖「上一步留下的状态」。
    /// </summary>
    private async Task<bool> ApplyStepChannelsAsync(string step, CancellationToken ct)
    {
        // 与配方页「预演执行计划」共用同一份通道表：现场看到的次序/气路就是机器要跑的。
        // foreach 里提前返回保留了原来的 && 短路语义（某路失败就不再继续设后面的路）。
        foreach (var (channel, on) in TestSteps.Channels(step))
        {
            if (!await TrySetChannelAsync(channel, on, ct)) return false;
        }
        return true;
    }

    /// <summary>全开步骤：孔板 OpenHosize，判六项（含吸入功率/效率）。</summary>
    private async Task<bool> RunOpenStepAsync(TestRunState ctx, CancellationToken ct)
    {
        _stepIndex++;
        if (!await ApplyStepChannelsAsync(TestSteps.Open, ct))
        {
            await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
            return false;
        }

        if (!await WaitPhaseAsync(L("StepFullOpen", "Full Open Test"),
                TestSteps.Duration(_model, TestSteps.Open), ctx.StartedAt, ct))
        {
            await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
            return false;
        }

        var samples = await CollectSamplesAsync(3, ctx.Calibration.KShutH, applyShutH: false, ct);
        if (samples == null)
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct);
            return false;
        }

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            TestSteps.HoleSize(_model, TestSteps.Open),
            avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            _model.RotateVol, ctx.Environment.Temperature, ctx.Environment.Humidity,
            ctx.Environment.AtmosphericPressure));

        double rawQ = _model.UnitIsLiterPerSec ? res.TestQ_Ls : res.TestQ_M3Min;
        double qVal = ctx.Calibration.KOpenQ * Math.Round(rawQ, 3);
        double pVal = ctx.Calibration.KOpenPow * Math.Round(avgElec.Power, 3);
        double curVal = ctx.Calibration.KOpenCur * Math.Round(avgElec.Current, 2);
        double vacVal = Math.Round(res.CorrectH, 2);
        // 全开阶段同样能算出吸入功率与效率（同一组压力/功率/孔径），以前只是没记录。
        double openP2 = Math.Round(ctx.Calibration.KP2 * res.TestP2, 3);
        double openEta = Math.Round(
            ctx.Calibration.KEta * AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power), 3);

        var limits = _model.GetStepLimit(TestSteps.Open);
        var qStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Flow, qVal, limits.QLo, limits.QHi);
        var pStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Power, pVal, limits.PowerLo, limits.PowerHi);
        var cStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Current, curVal, limits.CurLo, limits.CurHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Vacuum, vacVal, limits.VacLo, limits.VacHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletPower, openP2, limits.P2Lo, limits.P2Hi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletEfficiency, openEta, limits.EfficLo, limits.EfficHi);

        ctx.Record.TestQ = Math.Round(qVal, 2);
        ctx.Record.TestOpenPower = Math.Round(pVal, 2);
        ctx.Record.TestOpenCurrent = Math.Round(curVal, 2);
        ctx.Record.TestOpenVac = vacVal;
        ctx.Record.TestOpenP2 = Math.Round(openP2, 2);
        ctx.Record.TestOpenEta = Math.Round(openEta, 2);

        ctx.Snapshot = CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - ctx.StartedAt).TotalSeconds,
            StepMessage = L("StepFullOpenFinish", "Full Open Test Finish"),
            StepIndex = _stepIndex,
            TotalSteps = _totalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            OpenFlow = MeasuredField.FromValue(qVal, qStatus),
            OpenPower = MeasuredField.FromValue(pVal, pStatus),
            OpenCurrent = MeasuredField.FromValue(curVal, cStatus),
            StepJudgements = ctx.Judgements.ToArray()
        };
        Publish(ctx.Snapshot);
        return true;
    }

    /// <summary>
    /// 效率档步骤（效率1/2/3）。三档的差异只有孔板、时长、通道组合和记录字段，
    /// 顺序可配之后必须合并成一个方法，否则「谁先执行」的规则会散落在三处。
    /// </summary>
    private async Task<bool> RunEfficiencyStepAsync(TestRunState ctx, string step, CancellationToken ct)
    {
        var (label, time, hole) = EfficiencyMeta(step);

        _stepIndex++;
        if (!await ApplyStepChannelsAsync(step, ct))
        {
            await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
            return false;
        }

        if (!await WaitPhaseAsync(label, time, ctx.StartedAt, ct))
        {
            await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
            return false;
        }

        var samples = await CollectSamplesAsync(3, ctx.Calibration.KShutH, applyShutH: false, ct);
        if (samples == null)
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct);
            return false;
        }

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            hole, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            _model.RotateVol, ctx.Environment.Temperature, ctx.Environment.Humidity,
            ctx.Environment.AtmosphericPressure));

        double p2 = Math.Round(ctx.Calibration.KP2 * res.TestP2, 3);
        // 效率分子必须用未乘 KP2 的原始 TestP2（对应 VB6 ComputeEta 读 g_AirPara.TestP2）
        double eta = Math.Round(
            ctx.Calibration.KEta * AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power), 3);
        double power = Math.Round(avgElec.Power, 2);
        double current = Math.Round(avgElec.Current, 2);
        double flow = Math.Round(res.TestQ_Ls, 2);
        double vacuum = Math.Round(avgH, 2);

        AssignEfficiencyRecord(ctx.Record, step, p2, eta, power, current, flow, vacuum);

        var limits = _model.GetStepLimit(step);
        JudgeEfficiencyStep(ctx.Judgements, limits, p2, eta, power, current, flow, vacuum);

        // 旧规则是「效率1 无条件赋值，2/3 只在更大时覆盖」，隐含了固定顺序。
        // 顺序可配后改成「第一个执行到的效率档无条件赋值」，语义与默认顺序完全一致。
        if (string.IsNullOrEmpty(ctx.ExportStep) || p2 > ctx.ExportP)
        {
            ctx.ExportP = p2;
            ctx.ExportEta = eta;
            ctx.ExportStep = step;
        }

        var exportLimits = _model.GetStepLimit(ctx.ExportStep);
        var p2Flag = FlagIf(exportLimits, JudgeItemKeys.InletPower, ctx.ExportP, exportLimits.P2Lo, exportLimits.P2Hi);
        var etaFlag = FlagIf(exportLimits, JudgeItemKeys.InletEfficiency, ctx.ExportEta, exportLimits.EfficLo, exportLimits.EfficHi);

        ctx.Snapshot = CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - ctx.StartedAt).TotalSeconds,
            StepMessage = EfficiencyFinishMessage(step),
            StepIndex = _stepIndex,
            TotalSteps = _totalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            InletPower = MeasuredField.FromValue(ctx.ExportP, p2Flag),
            InletEfficiency = MeasuredField.FromValue(ctx.ExportEta, etaFlag),
            InletLimitStep = ctx.ExportStep,
            StepJudgements = ctx.Judgements.ToArray()
        };
        Publish(ctx.Snapshot);
        return true;
    }

    /// <summary>全闭步骤：无孔板，风量/吸入功率/效率按 0 参与判定。</summary>
    private async Task<bool> RunVacuumStepAsync(TestRunState ctx, CancellationToken ct)
    {
        _stepIndex++;
        if (!await ApplyStepChannelsAsync(TestSteps.Vac, ct))
        {
            await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
            return false;
        }

        if (!await WaitPhaseAsync(L("StepVacuum", "Vacuum Test"),
                TestSteps.Duration(_model, TestSteps.Vac), ctx.StartedAt, ct))
        {
            await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
            return false;
        }

        var samples = await CollectSamplesAsync(3, ctx.Calibration.KShutH, applyShutH: true, ct);
        if (samples == null)
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct);
            return false;
        }

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            0, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            _model.RotateVol, ctx.Environment.Temperature, ctx.Environment.Humidity,
            ctx.Environment.AtmosphericPressure));

        double hVal = Math.Round(res.CorrectH, 2);
        double vacQ = Math.Round(res.TestQ_Ls, 2);
        double vacP2 = Math.Round(ctx.Calibration.KP2 * res.TestP2, 3);
        double vacEta = Math.Round(
            ctx.Calibration.KEta * AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power), 3);
        double vacPower = Math.Round(avgElec.Power, 2);
        double vacCurrent = Math.Round(avgElec.Current, 2);

        var limits = _model.GetStepLimit(TestSteps.Vac);
        var hStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Vacuum, hVal, limits.VacLo, limits.VacHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Power, vacPower, limits.PowerLo, limits.PowerHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Current, vacCurrent, limits.CurLo, limits.CurHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Flow, vacQ, limits.QLo, limits.QHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletPower, vacP2, limits.P2Lo, limits.P2Hi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletEfficiency, vacEta, limits.EfficLo, limits.EfficHi);

        ctx.Record.TestVacuum = hVal;
        ctx.Record.TestVacPower = vacPower;
        ctx.Record.TestVacCurrent = vacCurrent;
        ctx.Record.TestVacQ = vacQ;
        ctx.Record.TestVacP2 = vacP2;
        ctx.Record.TestVacEta = vacEta;

        ctx.Snapshot = CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - ctx.StartedAt).TotalSeconds,
            StepMessage = L("StepVacuumFinish", "Vacuum Test Finish"),
            StepIndex = _stepIndex,
            TotalSteps = _totalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            MaxVacuum = MeasuredField.FromValue(hVal, hStatus),
            StepJudgements = ctx.Judgements.ToArray()
        };
        Publish(ctx.Snapshot);
        return true;
    }

    private (string Label, int Time, double Hole) EfficiencyMeta(string step) => (
        step switch
        {
            TestSteps.Eta1 => L("StepEfficiency1", "Efficiency 1 Test"),
            TestSteps.Eta2 => L("StepEfficiency2", "Efficiency 2 Test"),
            _ => L("StepEfficiency3", "Efficiency 3 Test")
        },
        // 时长与孔板走共享映射，预演面板拿到的就是这里的数字。
        TestSteps.Duration(_model, step),
        TestSteps.HoleSize(_model, step));

    private string EfficiencyFinishMessage(string step) => step switch
    {
        TestSteps.Eta1 => L("StepEfficiencyFinish", "Efficiency Test Finish"),
        TestSteps.Eta2 => L("StepEfficiency2Finish", "Efficiency 2 Test Finish"),
        _ => L("StepEfficiency3Finish", "Efficiency 3 Test Finish")
    };

    /// <summary>三档效率各自写自己的记录字段，不能混用（报告与回算都按这些列取数）。</summary>
    private static void AssignEfficiencyRecord(
        TestRecord record, string step,
        double p2, double eta, double power, double current, double flow, double vacuum)
    {
        switch (step)
        {
            case TestSteps.Eta1:
                record.TestP2 = Math.Round(p2, 2);
                record.TestEta = Math.Round(eta, 2);
                record.TestPow1 = power;
                record.TestCur1 = current;
                record.TestQ1 = flow;
                record.TestVacuum1 = vacuum;
                break;
            case TestSteps.Eta2:
                record.TestP22 = Math.Round(p2, 2);
                record.TestEta2 = Math.Round(eta, 2);
                record.TestPow2 = power;
                record.TestCur2 = current;
                record.TestQ2 = flow;
                record.TestVacuum2 = vacuum;
                break;
            case TestSteps.Eta3:
                record.TestP3 = Math.Round(p2, 2);
                record.TestEta3 = Math.Round(eta, 2);
                record.TestPow3 = power;
                record.TestCur3 = current;
                record.TestQ3 = flow;
                record.TestVacuum3 = vacuum;
                break;
        }
    }

    private async Task TurnOffRedLightAfterDelayAsync(int seconds, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, seconds)), ct);
            await TrySetChannelAsync(3, false, ct);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 切换继电器并校验应答。
    /// VB6 把 OperateOnOff 的返回值全部丢弃（frmMain.frm:2378/2383/2396/2406/2417 等），
    /// 板卡掉线或应答不符时气缸不动作，但流程照常走完，会基于错误气路算出 TestQ/TestP2/TestVacuum
    /// 并写库、判 OK/NG —— 属于静默错数据。驱动层已能返回 false，这里必须接住。
    /// </summary>
    /// <summary>判定一项并记入明细；返回状态供界面行直接复用，避免二次计算。</summary>
    private static JudgementStatus Judge(
        List<StepJudgement> list, string step, string itemKey, double value, double lo, double hi)
    {
        var status = AirParaCalculator.JudgeRange(value, lo, hi);
        list.Add(new StepJudgement(step, itemKey, value, lo, hi, status));
        return status;
    }

    /// <summary>
    /// 按配方开关决定是否判定。关掉的指标照常测量、照常落库与进报告，
    /// 只是不参与 OK/NG 汇总，所以这里返回 NotTested 而不是 Ok。
    /// </summary>
    private static JudgementStatus JudgeIf(
        List<StepJudgement> list, ModelStepLimit limits, string itemKey, double value, double lo, double hi)
        => limits.IsJudged(itemKey)
            ? Judge(list, limits.Step, itemKey, value, lo, hi)
            : JudgementStatus.NotTested;

    private static JudgementStatus FlagIf(ModelStepLimit limits, string itemKey, double value, double lo, double hi)
        => limits.IsJudged(itemKey)
            ? AirParaCalculator.JudgeRange(value, lo, hi)
            : JudgementStatus.NotTested;

    /// <summary>
    /// 效率步骤判六项：吸入功率、吸入效率，以及本步实测的功率/电流/风量/真空度。
    /// 后四项在 v2 之前只记录不判定，导致「效率 2 阶段电流超差」这类问题被静默放过。
    /// v3 起每项还受配方开关控制（<see cref="ModelStepLimit.IsJudged"/>）。
    /// </summary>
    private static void JudgeEfficiencyStep(
        List<StepJudgement> list, ModelStepLimit limits,
        double p2, double eta, double power, double current, double flow, double vacuum)
    {
        JudgeIf(list, limits, JudgeItemKeys.InletPower, p2, limits.P2Lo, limits.P2Hi);
        JudgeIf(list, limits, JudgeItemKeys.InletEfficiency, eta, limits.EfficLo, limits.EfficHi);
        JudgeIf(list, limits, JudgeItemKeys.Power, power, limits.PowerLo, limits.PowerHi);
        JudgeIf(list, limits, JudgeItemKeys.Current, current, limits.CurLo, limits.CurHi);
        JudgeIf(list, limits, JudgeItemKeys.Flow, flow, limits.QLo, limits.QHi);
        JudgeIf(list, limits, JudgeItemKeys.Vacuum, vacuum, limits.VacLo, limits.VacHi);
    }

    private async Task<bool> TrySetChannelAsync(int channel, bool on, CancellationToken ct)
    {
        bool ok;
        try
        {
            ok = await _io.SetChannelAsync(channel, on, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[IO] 继电器通道 {channel} 置 {(on ? "ON" : "OFF")} 异常：{ex.Message}");
            return false;
        }

        if (!ok)
            LogMessage?.Invoke($"[IO] 继电器通道 {channel} 置 {(on ? "ON" : "OFF")} 失败（无应答或应答不符）");

        return ok;
    }

    /// <summary>
    /// 初始化气缸与红绿灯（对应 VB6 initCylinder，frmMain.frm:2096-2106）。
    /// 四路全部成功才返回 true；任一路失败说明气路状态不可信，测试不得开始。
    /// </summary>
    private async Task<bool> InitCylindersAsync(CancellationToken ct)
    {
        _redLightCts?.Cancel();
        bool ok = await TrySetChannelAsync(3, false, ct);
        ok &= await TrySetChannelAsync(4, false, ct);
        ok &= await TrySetChannelAsync(1, true, ct);
        ok &= await TrySetChannelAsync(2, false, ct);
        return ok;
    }

    private async Task AbortTestAsync(string stepMessage, CancellationToken ct)
    {
        _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
        bool outputsSafe = false;
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linkedCts.CancelAfter(TimeSpan.FromSeconds(2));
            outputsSafe = await InitCylindersAsync(linkedCts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogMessage?.Invoke($"[IO] Safety reset threw an exception: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke("[IO] Safety reset timed out; hardware state is unknown.");
        }

        Publish(CurrentSnapshot with
        {
            Phase = outputsSafe ? TestPhase.Failed : TestPhase.Unsafe,
            OverallStatus = JudgementStatus.NotTested,
            OutputsSafe = outputsSafe,
            StepMessage = outputsSafe
                ? stepMessage
                : L("ErrOutputsUnsafe", "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
        });
    }

    private async Task<bool> WaitPhaseAsync(string label, int targetSeconds, DateTime startedAt, CancellationToken ct)
    {
        int waitSec = Math.Max(1, targetSeconds - 1);
        for (int i = 0; i < waitSec; i++)
        {
            var elec = await _electric.ReadAsync(ct);
            if (!elec.HasValue) return false;

            var scaled = ScaleDcElectric(elec.Value);
            if (scaled.Current <= 0.05) return false;

            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.WaitingStabilize,
                ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                StepMessage = $"{label}：{i + 1}s",
                StepIndex = _stepIndex,
                TotalSteps = _totalSteps,
                StepProgress = (i + 1.0) / waitSec,
                StepRemainingSeconds = waitSec - i - 1,
                LiveElectric = scaled
            });
            await Task.Delay(1000, ct);
        }
        return true;
    }

    private async Task<(ElectricReading AvgElectric, List<double> Pressures)?> CollectSamplesAsync(
        int count,
        double shutHFactor,
        bool applyShutH,
        CancellationToken ct)
    {
        var volts = new List<double>();
        var curs = new List<double>();
        var pows = new List<double>();
        var freqs = new List<double>();
        var pressures = new List<double>();

        for (int i = 0; i < count; i++)
        {
            var elec = await _electric.ReadAsync(ct);
            var press = await _pressure.ReadPressureAsync(ct);

            // ⚠️ 读取失败必须显式中止，绝不能当 0 用：VB6 的 Read_CONST211 失败时静默返回 0
            // （modCONST218A.bas:55-89），0 会流入 IEC 计算导致流量/效率/真空度全错并被判 NG 写库。
            if (!elec.HasValue)
            {
                LogMessage?.Invoke("[Sample] 电参数仪读取失败（无应答或 CRC 校验不符）");
                _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                return null;
            }

            if (!press.HasValue)
            {
                LogMessage?.Invoke("[Sample] 真空表读取失败（无应答或响应无法解析）");
                _lastSampleFailure = L("ErrVacuumRead", "Vacuum Read Error - Test Fail");
                return null;
            }

            var scaled = ScaleDcElectric(elec.Value);
            if (scaled.Current <= 0.05)
            {
                LogMessage?.Invoke("[Sample] 采样期间电流跌落，判定为产品下电");
                _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                return null;
            }

            volts.Add(scaled.Voltage);
            curs.Add(scaled.Current);
            pows.Add(scaled.Power);
            freqs.Add(scaled.Frequency);
            pressures.Add(press.Value * (applyShutH ? shutHFactor : 1.0));

            if (i < count - 1) await Task.Delay(200, ct);
        }

        var avg = new ElectricReading(
            AirParaCalculator.AggregateAverage(volts),
            AirParaCalculator.AggregateAverage(curs),
            AirParaCalculator.AggregateAverage(pows),
            AirParaCalculator.AggregateAverage(freqs));
        return (avg, pressures);
    }
}
