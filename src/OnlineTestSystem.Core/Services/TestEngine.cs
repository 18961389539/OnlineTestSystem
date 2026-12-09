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
            _totalSteps = (_model.EnableOpenTest ? 1 : 0)
                        + (_model.EnableEta1Test ? 1 : 0)
                        + (_model.EnableEta2Test ? 1 : 0)
                        + (_model.EnableEta3Test ? 1 : 0)
                        + (_model.EnableVacTest ? 1 : 0);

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

            double exportP = 0, exportEta = 0;

            if (_model.EnableOpenTest)
            {
                _stepIndex++;
                if (!await TrySetChannelAsync(1, false, ct) || !await TrySetChannelAsync(2, true, ct))
                {
                    await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
                    return null;
                }

                if (!await WaitPhaseAsync(L("StepFullOpen", "Full Open Test"), _model.QTime, startedAt, ct))
                {
                    await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
                    return null;
                }
                var samples = await CollectSamplesAsync(3, calib.KShutH, applyShutH: false, ct);
                if (samples == null) { await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct); return null; }

                var avgElec = samples.Value.AvgElectric;
                var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
                var res = AirParaCalculator.ComputeIec(new IecComputeInput(
                    _model.OpenHosize, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
                    _model.RotateVol, env.Temperature, env.Humidity, env.AtmosphericPressure));

                double rawQ = _model.UnitIsLiterPerSec ? res.TestQ_Ls : res.TestQ_M3Min;
                double qVal = calib.KOpenQ * Math.Round(rawQ, 3);
                double pVal = calib.KOpenPow * Math.Round(avgElec.Power, 3);
                double curVal = calib.KOpenCur * Math.Round(avgElec.Current, 2);

                var qStatus = AirParaCalculator.JudgeRange(qVal, _model.QLo, _model.QHi);
                var pStatus = AirParaCalculator.JudgeRange(pVal, _model.OpenPowerLo, _model.OpenPowerHi);
                var cStatus = AirParaCalculator.JudgeRange(curVal, _model.OpenCurLo, _model.OpenCurHi);

                record.TestQ = Math.Round(qVal, 2);
                record.TestOpenPower = Math.Round(pVal, 2);
                record.TestOpenCurrent = Math.Round(curVal, 2);

                snap = CurrentSnapshot with
                {
                    ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                    StepMessage = L("StepFullOpenFinish", "Full Open Test Finish"),
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StepProgress = 1,
                    StepRemainingSeconds = 0,
                    OpenFlow = MeasuredField.FromValue(qVal, qStatus),
                    OpenPower = MeasuredField.FromValue(pVal, pStatus),
                    OpenCurrent = MeasuredField.FromValue(curVal, cStatus)
                };
                Publish(snap);
            }

            if (_model.EnableEta1Test)
            {
                _stepIndex++;
                if (!await TrySetChannelAsync(1, true, ct) || !await TrySetChannelAsync(2, false, ct))
                {
                    await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
                    return null;
                }

                if (!await WaitPhaseAsync(L("StepEfficiency1", "Efficiency 1 Test"), _model.EtaTime, startedAt, ct))
                {
                    await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
                    return null;
                }
                var samples = await CollectSamplesAsync(3, calib.KShutH, applyShutH: false, ct);
                if (samples == null) { await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct); return null; }

                var avgElec = samples.Value.AvgElectric;
                var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
                var res = AirParaCalculator.ComputeIec(new IecComputeInput(
                    _model.PHosize, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
                    _model.RotateVol, env.Temperature, env.Humidity, env.AtmosphericPressure));

                double p2 = Math.Round(calib.KP2 * res.TestP2, 3);
                // 效率分子必须用未乘 KP2 的原始 TestP2（对应 VB6 ComputeEta 读 g_AirPara.TestP2）
                double eta = Math.Round(calib.KEta * AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power), 3);

                record.TestP2 = Math.Round(p2, 2);
                record.TestEta = Math.Round(eta, 2);
                record.TestPow1 = Math.Round(avgElec.Power, 2);
                record.TestCur1 = Math.Round(avgElec.Current, 2);
                record.TestQ1 = Math.Round(res.TestQ_Ls, 2);
                record.TestVacuum1 = Math.Round(avgH, 2);

                exportP = p2;
                exportEta = eta;
                var etaP2Flag = AirParaCalculator.JudgeRange(exportP, _model.P2Lo, _model.P2Hi);
                var etaValFlag = AirParaCalculator.JudgeRange(exportEta, _model.EfficLo, _model.EfficHi);

                snap = CurrentSnapshot with
                {
                    ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                    StepMessage = L("StepEfficiencyFinish", "Efficiency Test Finish"),
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StepProgress = 1,
                    StepRemainingSeconds = 0,
                    InletPower = MeasuredField.FromValue(exportP, etaP2Flag),
                    InletEfficiency = MeasuredField.FromValue(exportEta, etaValFlag)
                };
                Publish(snap);
            }

            if (_model.EnableEta2Test)
            {
                _stepIndex++;
                if (!await TrySetChannelAsync(1, false, ct) || !await TrySetChannelAsync(2, true, ct))
                {
                    await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
                    return null;
                }
                if (!await WaitPhaseAsync(L("StepEfficiency2", "Efficiency 2 Test"), _model.EtaTime2, startedAt, ct))
                {
                    await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
                    return null;
                }
                var samples = await CollectSamplesAsync(3, calib.KShutH, applyShutH: false, ct);
                if (samples == null) { await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct); return null; }

                var avgElec = samples.Value.AvgElectric;
                var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
                var res = AirParaCalculator.ComputeIec(new IecComputeInput(
                    _model.PHosize2, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
                    _model.RotateVol, env.Temperature, env.Humidity, env.AtmosphericPressure));

                double p22 = Math.Round(calib.KP2 * res.TestP2, 3);
                double eta2 = Math.Round(calib.KEta * AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power), 3);

                record.TestP22 = Math.Round(p22, 2);
                record.TestEta2 = Math.Round(eta2, 2);
                record.TestPow2 = avgElec.Power;
                record.TestCur2 = Math.Round(avgElec.Current, 2);
                record.TestQ2 = Math.Round(res.TestQ_Ls, 2);
                record.TestVacuum2 = Math.Round(avgH, 2);

                if (!_model.EnableEta1Test || p22 > exportP)
                {
                    exportP = p22;
                    exportEta = eta2;
                }
                var etaP2Flag = AirParaCalculator.JudgeRange(exportP, _model.P2Lo, _model.P2Hi);
                var etaValFlag = AirParaCalculator.JudgeRange(exportEta, _model.EfficLo, _model.EfficHi);

                snap = CurrentSnapshot with
                {
                    ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                    StepMessage = L("StepEfficiency2Finish", "Efficiency 2 Test Finish"),
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StepProgress = 1,
                    StepRemainingSeconds = 0,
                    InletPower = MeasuredField.FromValue(exportP, etaP2Flag),
                    InletEfficiency = MeasuredField.FromValue(exportEta, etaValFlag)
                };
                Publish(snap);
            }

            if (_model.EnableEta3Test)
            {
                _stepIndex++;
                if (!await TrySetChannelAsync(1, false, ct) || !await TrySetChannelAsync(2, false, ct)
                    || !await TrySetChannelAsync(3, false, ct) || !await TrySetChannelAsync(4, true, ct))
                {
                    await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
                    return null;
                }
                if (!await WaitPhaseAsync(L("StepEfficiency3", "Efficiency 3 Test"), _model.EtaTime3, startedAt, ct))
                {
                    await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
                    return null;
                }
                var samples = await CollectSamplesAsync(3, calib.KShutH, applyShutH: false, ct);
                if (samples == null) { await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct); return null; }

                var avgElec = samples.Value.AvgElectric;
                var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
                var res = AirParaCalculator.ComputeIec(new IecComputeInput(
                    _model.PHosize3, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
                    _model.RotateVol, env.Temperature, env.Humidity, env.AtmosphericPressure));

                double p3 = Math.Round(calib.KP2 * res.TestP2, 3);
                double eta3 = Math.Round(calib.KEta * AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power), 3);

                record.TestP3 = Math.Round(p3, 2);
                record.TestEta3 = Math.Round(eta3, 2);
                record.TestPow3 = Math.Round(avgElec.Power, 2);
                record.TestCur3 = Math.Round(avgElec.Current, 2);
                record.TestQ3 = Math.Round(res.TestQ_Ls, 2);
                record.TestVacuum3 = Math.Round(avgH, 2);

                if ((!_model.EnableEta1Test && !_model.EnableEta2Test) || p3 > exportP)
                {
                    exportP = p3;
                    exportEta = eta3;
                }
                var etaP2Flag = AirParaCalculator.JudgeRange(exportP, _model.P2Lo, _model.P2Hi);
                var etaValFlag = AirParaCalculator.JudgeRange(exportEta, _model.EfficLo, _model.EfficHi);

                snap = CurrentSnapshot with
                {
                    ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                    StepMessage = L("StepEfficiency3Finish", "Efficiency 3 Test Finish"),
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StepProgress = 1,
                    StepRemainingSeconds = 0,
                    InletPower = MeasuredField.FromValue(exportP, etaP2Flag),
                    InletEfficiency = MeasuredField.FromValue(exportEta, etaValFlag)
                };
                Publish(snap);
            }

            if (_model.EnableVacTest)
            {
                _stepIndex++;
                if (!await TrySetChannelAsync(1, true, ct) || !await TrySetChannelAsync(2, true, ct))
                {
                    await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
                    return null;
                }

                if (!await WaitPhaseAsync(L("StepVacuum", "Vacuum Test"), _model.VacTime, startedAt, ct))
                {
                    await AbortTestAsync(L("ErrPowerOff", "Power Off - Test Fail"), ct);
                    return null;
                }
                var samples = await CollectSamplesAsync(3, calib.KShutH, applyShutH: true, ct);
                if (samples == null) { await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct); return null; }

                var avgElec = samples.Value.AvgElectric;
                var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
                var res = AirParaCalculator.ComputeIec(new IecComputeInput(
                    0, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
                    _model.RotateVol, env.Temperature, env.Humidity, env.AtmosphericPressure));

                double hVal = Math.Round(res.CorrectH, 2);
                var hStatus = AirParaCalculator.JudgeRange(hVal, _model.VacuumLo, _model.VacuumHi);
                record.TestVacuum = hVal;

                snap = CurrentSnapshot with
                {
                    ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                    StepMessage = L("StepVacuumFinish", "Vacuum Test Finish"),
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StepProgress = 1,
                    StepRemainingSeconds = 0,
                    MaxVacuum = MeasuredField.FromValue(hVal, hStatus)
                };
                Publish(snap);
            }

            bool isNg =
                CurrentSnapshot.OpenFlow.Status == JudgementStatus.Ng ||
                CurrentSnapshot.OpenPower.Status == JudgementStatus.Ng ||
                CurrentSnapshot.OpenCurrent.Status == JudgementStatus.Ng ||
                CurrentSnapshot.InletPower.Status == JudgementStatus.Ng ||
                CurrentSnapshot.InletEfficiency.Status == JudgementStatus.Ng ||
                CurrentSnapshot.MaxVacuum.Status == JudgementStatus.Ng;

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
