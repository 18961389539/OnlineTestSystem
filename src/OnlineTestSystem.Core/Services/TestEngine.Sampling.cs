using System.Runtime.ExceptionServices;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Sampling 部分（partial 拆分，主文件为 TestEngine.cs）。
/// </summary>
public sealed partial class TestEngine
{
    /// <summary>
    /// 一拍采样的设备读数批次：程控电源容差 / 电表 / 真空计各占独立 COM 口，必须并发读。
    /// 串行 await 会让每拍节拍 = 三次通信往返之和；并发后节拍 = 最慢一路。
    /// 每路异常单独捕获，由调用方按既有优先级（电源 → 电表 → 真空计）判定，
    /// 保证并发化不改变「先报哪个失败」以及异常原样上抛的语义。
    /// </summary>
    private readonly record struct SampleBatch(
        SupplyCheckResult Supply,
        Exception? SupplyError,
        ElectricReading? Electric,
        Exception? ElectricError,
        double? Pressure,
        Exception? PressureError);

    private async Task<SampleBatch> ReadSampleBatchAsync(bool readPressure, CancellationToken ct)
    {
        var supplyTask = CaptureDeviceReadAsync(() => _supply.CheckToleranceAsync(ct), ct);
        var electricTask = CaptureDeviceReadAsync(() => _electric.ReadAsync(ct), ct);
        var pressureTask = readPressure
            ? CaptureDeviceReadAsync(() => _pressure.ReadPressureAsync(ct), ct)
            : Task.FromResult<(double? Value, Exception? Error)>((null, null));

        // 三路一起等：任一路慢都不会让另外两路的读数丢失，也不会留下未完成的串口读。
        await Task.WhenAll(supplyTask, electricTask, pressureTask).ConfigureAwait(false);

        var (supply, supplyError) = await supplyTask.ConfigureAwait(false);
        var (electric, electricError) = await electricTask.ConfigureAwait(false);
        var (pressure, pressureError) = await pressureTask.ConfigureAwait(false);

        return new SampleBatch(
            supply ?? new SupplyCheckResult(false, "ErrSupplyRead"), supplyError,
            electric, electricError,
            pressure, pressureError);
    }

    /// <summary>
    /// 单路设备读取的异常隔离：只读命令并发发出后，一路抛异常不能把另一路更该先报的失败（如电源掉电）吞掉；
    /// 取消仍然原样上抛，由上层按取消处理而不是当成设备故障。
    /// </summary>
    private static async Task<(T Value, Exception? Error)> CaptureDeviceReadAsync<T>(
        Func<Task<T>> read, CancellationToken ct)
    {
        try
        {
            return (await read().ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (default!, ex);
        }
    }

    private static void RethrowPreservingStack(Exception error)
        => ExceptionDispatchInfo.Capture(error).Throw();

    /// <summary>
    /// 待机温湿度刷新周期：环境量本身变化很慢，按配置的 2~5s 慢周期读串口；
    /// 但必须小于环境质量监视器的「时间戳过期」阈值（留 20% 余量），否则观测间隔会被误判成数据过期。
    /// </summary>
    private int ResolveStandbyEnvironmentRefreshMs(MonitorPollingOptions options)
        => options.EffectiveEnvironmentRefreshMs(DataQualityOptions.TimestampStaleAfterMs);

    private DataQualityStreamMonitor CreateEnvironmentQualityMonitor()
    {
        // 环境传感器刷新频率高且显示分辨率有限（0.1°C/0.1%RH），冻结阈值比采样通道更宽，
        // 避免环境正常缓慢变化时因舍入重复值误报。
        var options = DataQualityOptions with
        {
            MaxConsecutiveIdentical = Math.Max(DataQualityOptions.MaxConsecutiveIdentical * 3, 12)
        };
        return new DataQualityStreamMonitor(options, "Environment", "Monitor");
    }

    private void BeginDataQualityRun()
    {
        _currentDataQuality = new DataQualityReport
        {
            Version = "DQ-1.0",
            FormalMethod = DataQualityOptions.FormalMethod,
            Options = DataQualityOptions,
            CreatedAt = DateTimeOffset.Now,
            IsValidJudgement = true
        };
        _runAlarmKeys.Clear();
        _stepQualityMonitor = null;
        _environmentQualityMonitor = CreateEnvironmentQualityMonitor();
    }

    private void RaiseDataQualityAlarm(DataQualityAlarm alarm)
    {
        if (_currentRunData?.Run != null)
        {
            string key = $"{alarm.Code}|{alarm.Signal}|{alarm.Step}|{alarm.Stage}";
            if (!_runAlarmKeys.Add(key)) return;
            if (!_currentDataQuality.Alarms.Any(x =>
                    x.Code == alarm.Code && x.Signal == alarm.Signal
                    && x.Step == alarm.Step && x.Stage == alarm.Stage))
            {
                _currentDataQuality.Alarms.Add(alarm);
            }
            RecordTestEvent("DataQuality", alarm.Code,
                $"{alarm.Signal}: {alarm.Message} {alarm.Detail}".Trim(),
                success: alarm.Severity != DataQualityCodes.SeverityCritical);
        }
        LogMessage?.Invoke(
            $"[DataQuality] {alarm.Code} [{alarm.Signal}@{alarm.Step}/{alarm.Stage}] {alarm.Message} {alarm.Detail}".Trim());
        try
        {
            DataQualityAlarmRaised?.Invoke(alarm);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[DataQuality] Alarm subscriber failed: {ex.Message}");
        }
    }

    private DataQualityIssueFlags ObserveStepQuality(
        string signal, double value, DateTimeOffset timestamp, long elapsedMs)
    {
        if (!DataQualityOptions.Enabled || _stepQualityMonitor == null) return DataQualityIssueFlags.None;
        var observation = _stepQualityMonitor.Observe(signal, value, timestamp, elapsedMs);
        foreach (var alarm in observation.Alarms) RaiseDataQualityAlarm(alarm);
        return observation.Issues;
    }

    private static void ApplyQualityFlagsToSample(TestSample? sample, DataQualityIssueFlags flags)
    {
        if (sample == null || flags == DataQualityIssueFlags.None) return;
        string text = flags.ToString();
        sample.Quality = "Abnormal";
        sample.QualityReason = text;
        sample.DataQualityFlags = text;
        if (flags.HasFlag(DataQualityIssueFlags.TimestampDuplicate)
            || flags.HasFlag(DataQualityIssueFlags.TimestampStale)
            || flags.HasFlag(DataQualityIssueFlags.TimestampOutOfOrder)
            || flags.HasFlag(DataQualityIssueFlags.NonFinite))
        {
            sample.Discarded = true;
            sample.DiscardReason = text;
        }
    }

    private void ObserveEnvironmentQuality(EnvironmentReading raw, bool isMockSource)
    {
        if (!DataQualityOptions.Enabled || isMockSource) return;
        var ts = DateTimeOffset.Now;
        ObserveEnvironmentSignal("Temperature", raw.Temperature, ts);
        ObserveEnvironmentSignal("Humidity", raw.Humidity, ts);
        ObserveEnvironmentSignal("Pressure", raw.AtmosphericPressure, ts);
    }

    private void ObserveEnvironmentSignal(string signal, double value, DateTimeOffset timestamp)
    {
        if (!double.IsFinite(value)) return;
        var observation = _environmentQualityMonitor.Observe(signal, value, timestamp);
        foreach (var alarm in observation.Alarms) RaiseDataQualityAlarm(alarm);
    }

    /// <summary>
    /// 读取环境数据并做有效性分类（v3.7）。
    /// 关键区别：传感器未配置 / 断开 / 读取失败 / 数据帧无效 / 实测超出允许范围
    /// 必须给出不同的原因码，并通过 Raw* 保留原始测量值。旧实现把它们统一压成
    /// Default/Mixed，现场无法判断「该修传感器」还是「车间环境真的超限」。
    /// </summary>
    private async Task<EnvironmentReading> ReadEnvironmentSafeAsync(
        CancellationToken ct,
        MonitorErrorLogCoalescer? errorLog = null)
    {
        var sampledAt = DateTimeOffset.Now;
        string sensorId = _settings.ComDwsp ?? string.Empty;
        var range = EnvironmentPolicyEvaluator.RangeOf(_model);
        string policy = EnvironmentPolicyEvaluator.ResolvePolicy(_settings).ToString();

        EnvironmentReading FallbackDefaults(string reason) => new(
            _settings.DefaultTempC,
            _settings.DefaultHumidityRh,
            _settings.DefaultPressureKpa,
            "Default",
            EnvironmentDataQuality.Default,
            "Temperature,Humidity,Pressure",
            double.NaN,
            double.NaN,
            double.NaN,
            reason,
            sensorId,
            sampledAt,
            null,
            policy);

        if (!_settings.EnableTempHumiSensor)
            return FallbackDefaults(EnvironmentReasonCodes.SensorNotConfigured);

        if (!_tempHumi.IsConnected)
            return FallbackDefaults(EnvironmentReasonCodes.SensorDisconnected);

        EnvironmentReading? reading = null;
        try
        {
            reading = await _tempHumi.ReadAsync(ct);
            // 传感器通信恢复后输出一条恢复日志；此前没有错误时 Recover 不会产生输出。
            errorLog?.Recover("environment-sensor", "Environment sensor read recovered", DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            string failure = $"Environment sensor read failed ({EnvironmentReasonCodes.SensorReadFailed}): {ex.Message}";
            if (errorLog != null)
                errorLog.Report("environment-sensor", failure, DateTimeOffset.UtcNow);
            else
                LogMessage?.Invoke(failure);
            return FallbackDefaults(EnvironmentReasonCodes.SensorReadFailed);
        }

        if (!reading.HasValue)
            return FallbackDefaults(EnvironmentReasonCodes.SensorReadFailed);

        if (reading.Value.Quality == EnvironmentDataQuality.Invalid)
            return FallbackDefaults(EnvironmentReasonCodes.SensorInvalid);

        var raw = reading.Value;
        string source = string.IsNullOrWhiteSpace(raw.Source) ? "Sensor" : raw.Source;
        bool isMockSource = string.Equals(source, "Mock", StringComparison.OrdinalIgnoreCase);
        ObserveEnvironmentQuality(raw, isMockSource);
        bool validTemperature = double.IsFinite(raw.Temperature)
                                && raw.Temperature >= range.TemperatureMinC
                                && raw.Temperature <= range.TemperatureMaxC;
        bool validHumidity = double.IsFinite(raw.Humidity)
                             && raw.Humidity >= range.HumidityMinRh
                             && raw.Humidity <= range.HumidityMaxRh;
        bool validPressure = double.IsFinite(raw.AtmosphericPressure)
                             && raw.AtmosphericPressure >= range.PressureMinKpa
                             && raw.AtmosphericPressure <= range.PressureMaxKpa;

        double t = validTemperature ? raw.Temperature : _settings.DefaultTempC;
        double h = validHumidity ? raw.Humidity : _settings.DefaultHumidityRh;
        double p = validPressure ? raw.AtmosphericPressure : _settings.DefaultPressureKpa;

        var fallbackFields = new List<string>(3);
        if (!validTemperature) fallbackFields.Add("Temperature");
        if (!validHumidity) fallbackFields.Add("Humidity");
        if (!validPressure) fallbackFields.Add("Pressure");

        // 原始值存在但超范围 → OutOfRange；原始值缺失/NaN → 传感器数据问题。
        bool anyRawOutOfRange =
            (double.IsFinite(raw.Temperature) && !validTemperature)
            || (double.IsFinite(raw.Humidity) && !validHumidity)
            || (double.IsFinite(raw.AtmosphericPressure) && !validPressure);
        string fallbackReason = fallbackFields.Count == 0
            ? EnvironmentReasonCodes.None
            : anyRawOutOfRange
                ? EnvironmentReasonCodes.OutOfRange
                : EnvironmentReasonCodes.PartialFallback;

        if (fallbackFields.Count == 3)
        {
            return new EnvironmentReading(
                t, h, p,
                isMockSource ? "Mock" : "Default",
                isMockSource ? EnvironmentDataQuality.Mock : EnvironmentDataQuality.Default,
                string.Join(',', fallbackFields),
                raw.Temperature,
                raw.Humidity,
                raw.AtmosphericPressure,
                isMockSource ? EnvironmentReasonCodes.MockMode : fallbackReason,
                sensorId,
                sampledAt,
                null,
                policy);
        }

        if (fallbackFields.Count > 0)
            return new EnvironmentReading(
                t, h, p, "Mixed", EnvironmentDataQuality.Mixed,
                string.Join(',', fallbackFields),
                raw.Temperature,
                raw.Humidity,
                raw.AtmosphericPressure,
                isMockSource ? EnvironmentReasonCodes.MockMode : fallbackReason,
                sensorId,
                sampledAt,
                null,
                policy);

        var quality = isMockSource ? EnvironmentDataQuality.Mock : EnvironmentDataQuality.Measured;
        return new EnvironmentReading(
            t, h, p, source, quality, string.Empty,
            raw.Temperature,
            raw.Humidity,
            raw.AtmosphericPressure,
            isMockSource ? EnvironmentReasonCodes.MockMode : EnvironmentReasonCodes.None,
            sensorId,
            sampledAt,
            null,
            policy);
    }

    private async Task<bool> WaitPhaseAsync(string label, int targetSeconds, DateTime startedAt, CancellationToken ct)
    {
        // 只有配方显式启用自适应且当前步骤在允许范围内才使用自适应判断；
        // 标准规定固定时长的步骤保持原有固定等待，不做任何缩短。
        if (_model.AdaptiveStabilityEnabled && _model.IsAdaptiveStabilityEnabledFor(_currentStepId))
            return await WaitPhaseAdaptiveAsync(label, targetSeconds, startedAt, ct);

        int waitSec = Math.Max(1, targetSeconds - 1);
        for (int i = 0; i < waitSec; i++)
        {
            // 程控供电模式：稳压阶段全程监控电压/频率容差与电源故障位，超差立即中止。
            // 电源与电表各占独立串口，同一拍内并发读，失败判定顺序保持 电源 → 电表 → 断电。
            var batch = await ReadSampleBatchAsync(readPressure: false, ct);
            if (batch.SupplyError != null) RethrowPreservingStack(batch.SupplyError);
            var supplyCheck = batch.Supply;
            if (!supplyCheck.Ok)
            {
                LogMessage?.Invoke($"[Supply] Supply error during voltage stabilization: {supplyCheck.ErrorKey}");
                _lastSampleFailure = SupplyFailureMessage(supplyCheck.ErrorKey);
                return false;
            }

            // 稳压阶段的两种失败必须分开记：读不到电表是通讯问题，电流跌落才是产品下电。
            // 以前两者都直接返回 false，调用方统一报 "Power Off - Test Fail"，
            // 现场拿着「产品下电」去查产品，实际坏的是串口线或电表。
            if (batch.ElectricError != null) RethrowPreservingStack(batch.ElectricError);
            var elec = batch.Electric;
            if (!elec.HasValue)
            {
                LogMessage?.Invoke("[Wait] Electric meter read failed (no response or CRC mismatch)");
                _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                return false;
            }

            var elecNow = elec.Value;
            if (elecNow.Current <= _model.PowerOffResetCurrentA)
            {
                LogMessage?.Invoke("[Wait] Current dropped during voltage stabilization; treating as product power-off");
                _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                return false;
            }

            var sampledAt = DateTimeOffset.Now;
            long elapsedMs = (long)Math.Max(0, (DateTime.UtcNow - _currentTestStartedUtc).TotalMilliseconds);
            var recorded = RecordTestSample(
                "Stability", i + 1,
                elapsedMs,
                elecNow.Voltage, elecNow.Current, elecNow.Power, elecNow.Frequency,
                rawPressureKpa: null, vacuumKpa: null, flowLps: null,
                inletPowerW: null, inletEfficiencyPct: null);
            if (recorded != null) recorded.SampledAt = sampledAt.LocalDateTime;

            var qualityFlags = DataQualityIssueFlags.None;
            qualityFlags |= ObserveStepQuality("Voltage", elecNow.Voltage, sampledAt, elapsedMs);
            qualityFlags |= ObserveStepQuality("Current", elecNow.Current, sampledAt, elapsedMs);
            qualityFlags |= ObserveStepQuality("Power", elecNow.Power, sampledAt, elapsedMs);
            qualityFlags |= ObserveStepQuality("Frequency", elecNow.Frequency, sampledAt, elapsedMs);
            ApplyQualityFlagsToSample(recorded, qualityFlags);

            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.WaitingStabilize,
                ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                StepMessage = $"{label}：{i + 1}s",
                StepIndex = _stepIndex,
                TotalSteps = _totalSteps,
                StepProgress = (i + 1.0) / waitSec,
                StepRemainingSeconds = waitSec - i - 1,
                LiveElectric = elecNow
            });
            await Task.Delay(1000, ct);
        }

        _currentStabilityResults.Add(new StepStabilityResult(
            _currentStepId,
            StabilityModes.Fixed,
            IsStable: true,
            TimedOut: false,
            ElapsedMs: waitSec * 1000,
            SampleCount: waitSec));
        Publish(CurrentSnapshot with
        {
            StabilityStatus = StabilityModes.Fixed,
            StabilityTimedOut = false
        });
        return true;
    }

    /// <summary>
    /// 自适应稳定等待：按配置间隔采样电参数与真空度，滑动窗口连续稳定后提前结束等待；
    /// 到达最大等待仍未稳定则标记不稳定并继续正式采样（不丢弃本轮测量）。
    /// </summary>
    private async Task<bool> WaitPhaseAdaptiveAsync(
        string label, int targetSeconds, DateTime startedAt, CancellationToken ct)
    {
        var options = StabilityOptions.FromModel(_model);
        int fixedWaitMs = Math.Max(1, targetSeconds - 1) * 1000;
        // 自适应只允许提前，不延长原固定等待；同时不超过配置的最大等待。
        int maxWaitMs = Math.Min(options.MaxWaitMs, Math.Max(1000, fixedWaitMs));
        maxWaitMs = Math.Max(1, maxWaitMs);
        int minWaitMs = Math.Min(options.MinWaitMs, maxWaitMs);
        int intervalMs = Math.Max(1, options.SamplingIntervalMs);

        var stability = new AdaptiveStabilitySession(options, _model.EffectiveTestVoltage);
        var scheduler = new SamplingScheduler(intervalMs);
        int elapsedMs = 0;
        bool stable = false;
        bool timedOut = false;

        while (true)
        {
            // 只补目标起始间隔的剩余时间，且不超过本阶段最大等待的剩余时间。
            int remainingBeforeTick = Math.Max(0, maxWaitMs - elapsedMs);
            var tick = await scheduler.WaitForNextTickAsync(ct, maxDelayMs: remainingBeforeTick);
            try
            {
                // 自适应稳定阶段同样三路并读（电源容差 / 电表 / 真空度），节拍 = 最慢一路。
                var batch = await ReadSampleBatchAsync(readPressure: true, ct);
                if (batch.SupplyError != null) RethrowPreservingStack(batch.SupplyError);
                var supplyCheck = batch.Supply;
                if (!supplyCheck.Ok)
                {
                    LogMessage?.Invoke($"[Supply] Supply error during voltage stabilization: {supplyCheck.ErrorKey}");
                    _lastSampleFailure = SupplyFailureMessage(supplyCheck.ErrorKey);
                    return false;
                }

                if (batch.ElectricError != null) RethrowPreservingStack(batch.ElectricError);
                var elec = batch.Electric;
                if (!elec.HasValue)
                {
                    LogMessage?.Invoke("[Wait] Electric meter read failed (no response or CRC mismatch)");
                    _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                    return false;
                }

                var elecNow = elec.Value;
                if (elecNow.Current <= _model.PowerOffResetCurrentA)
                {
                    LogMessage?.Invoke("[Wait] Current dropped during voltage stabilization; treating as product power-off");
                    _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                    return false;
                }

                if (batch.PressureError != null) RethrowPreservingStack(batch.PressureError);
                var press = batch.Pressure;
                if (!press.HasValue)
                {
                    LogMessage?.Invoke("[Wait] Vacuum meter read failed during adaptive stability check");
                    _lastSampleFailure = L("ErrVacuumRead", "Vacuum Read Error - Test Fail");
                    return false;
                }

                double pressureKpa = press.Value * (_currentStepId == TestSteps.Vac ? _activeCalibration.KShutH : 1.0);
                double flowLs = 0;
                double efficiencyPct = 0;
                double inletPowerW = 0;
                double hole = TestSteps.HoleSize(_model, _currentStepId);
                if (hole > 0.1)
                {
                    var res = AirParaCalculator.ComputeIec(new IecComputeInput(
                        hole, elecNow.Voltage, elecNow.Current, elecNow.Power, pressureKpa,
                        _model.EffectiveTestVoltage,
                        _activeEnvironment.Temperature, _activeEnvironment.Humidity,
                        _activeEnvironment.AtmosphericPressure));
                    flowLs = res.TestQ_Ls;
                    inletPowerW = res.TestP2;
                    efficiencyPct = AirParaCalculator.RecomputeEta(res.TestP2, elecNow.Power);
                }

                stability.AddSample(new StabilitySample(
                    elecNow.Voltage, elecNow.Current, elecNow.Power, pressureKpa, flowLs, efficiencyPct));
                elapsedMs = (int)Math.Round(tick.ElapsedSinceStartMs);
                var sampledAtAdaptive = tick.SampledAt;
                long elapsedMsAdaptive = (long)Math.Max(0, (sampledAtAdaptive.UtcDateTime - _currentTestStartedUtc).TotalMilliseconds);
                var adaptiveRecorded = RecordTestSample(
                    "Stability", stability.SampleCount,
                    elapsedMsAdaptive,
                    elecNow.Voltage, elecNow.Current, elecNow.Power, elecNow.Frequency,
                    press.Value, pressureKpa, flowLs,
                    hole > 0.1 ? inletPowerW : null,
                    hole > 0.1 ? efficiencyPct : null);
                if (adaptiveRecorded != null) adaptiveRecorded.SampledAt = sampledAtAdaptive.LocalDateTime;

                var adaptiveFlags = DataQualityIssueFlags.None;
                adaptiveFlags |= ObserveStepQuality("Voltage", elecNow.Voltage, sampledAtAdaptive, elapsedMsAdaptive);
                adaptiveFlags |= ObserveStepQuality("Current", elecNow.Current, sampledAtAdaptive, elapsedMsAdaptive);
                adaptiveFlags |= ObserveStepQuality("Power", elecNow.Power, sampledAtAdaptive, elapsedMsAdaptive);
                adaptiveFlags |= ObserveStepQuality("Frequency", elecNow.Frequency, sampledAtAdaptive, elapsedMsAdaptive);
                adaptiveFlags |= ObserveStepQuality("Pressure", press.Value, sampledAtAdaptive, elapsedMsAdaptive);
                ApplyQualityFlagsToSample(adaptiveRecorded, adaptiveFlags);

                int remainingMs = Math.Max(0, maxWaitMs - elapsedMs);
                double progress = Math.Clamp((double)elapsedMs / maxWaitMs, 0, 1);
                Publish(CurrentSnapshot with
                {
                    Phase = TestPhase.WaitingStabilize,
                    ElapsedSeconds = (int)(DateTime.UtcNow - startedAt).TotalSeconds,
                    StepMessage = $"{label}：{elapsedMs / 1000.0:0.0}s",
                    StepIndex = _stepIndex,
                    TotalSteps = _totalSteps,
                    StepProgress = progress,
                    StepRemainingSeconds = (int)Math.Ceiling(remainingMs / 1000.0),
                    LiveElectric = elecNow
                });

                if (stability.IsStable && elapsedMs >= minWaitMs)
                {
                    stable = true;
                    break;
                }

                if (elapsedMs >= maxWaitMs)
                {
                    timedOut = true;
                    break;
                }
            }
            finally
            {
                scheduler.MarkTickCompleted();
            }
        }

        var timing = scheduler.Metrics;
        if (timing.OverrunCount > 0)
            LogMessage?.Invoke($"[Stability] Step '{_currentStepId}' sampling cadence: {timing.FormatSummary()}");

        var metrics = stability.LastEvaluation?.Metrics;
        _currentStabilityResults.Add(new StepStabilityResult(
            _currentStepId,
            stable ? StabilityModes.AdaptiveStable : StabilityModes.AdaptiveTimeout,
            IsStable: stable,
            TimedOut: timedOut,
            ElapsedMs: elapsedMs,
            SampleCount: stability.SampleCount,
            VoltageRangePct: metrics?.VoltageRangePct,
            VoltageDeviationPct: metrics?.VoltageDeviationPct,
            CurrentStdPct: metrics?.CurrentStdPct,
            CurrentSlopePct: metrics?.CurrentSlopePct,
            PowerCvPct: metrics?.PowerCvPct,
            VacuumRangePct: metrics?.VacuumRangePct,
            VacuumStdPct: metrics?.VacuumStdPct,
            FlowSlopePct: metrics?.FlowSlopePct,
            EfficiencyConsistencyPct: metrics?.EfficiencyConsistencyPct));

        Publish(CurrentSnapshot with
        {
            StabilityStatus = stable ? StabilityModes.AdaptiveStable : StabilityModes.AdaptiveTimeout,
            StabilityTimedOut = timedOut
        });

        if (stable)
            LogMessage?.Invoke($"[Stability] Step '{_currentStepId}' stable after {elapsedMs} ms ({stability.SampleCount} samples)");
        else
        {
            LogMessage?.Invoke($"[Stability] Step '{_currentStepId}' not stable within {maxWaitMs} ms ({stability.SampleCount} samples) - marked unstable");
            var lastSample = _currentRunData?.Samples.LastOrDefault(x =>
                string.Equals(x.Step, _currentStepId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Stage, "Stability", StringComparison.OrdinalIgnoreCase));
            if (lastSample != null)
            {
                lastSample.Quality = "Abnormal";
                lastSample.QualityReason = "StabilityTimeout";
            }
            RecordTestEvent("DataQuality", "StabilityTimeout",
                $"Step '{_currentStepId}' not stable within {maxWaitMs} ms ({stability.SampleCount} samples)", success: false);
        }

        return true;
    }

    private async Task<(ElectricReading AvgElectric, List<double> Pressures)?> CollectSamplesAsync(
        string step,
        int count,
        double shutHFactor,
        bool applyShutH,
        CancellationToken ct)
    {
        var volts = new List<double>(count);
        var curs = new List<double>(count);
        var pows = new List<double>(count);
        var freqs = new List<double>(count);
        var rawPressures = new List<double>(count);
        var pressures = new List<double>(count);
        var rawSamples = new List<(
            ElectricReading Elec,
            double RawPressure,
            double Pressure,
            long ElapsedMs,
            DateTimeOffset SampledAt,
            DataQualityIssueFlags OnlineFlags,
            TestSample? Sample)>(count);

        // 正式采样前冻结稳定阶段的参考基线，避免正式阶段的坏值反向污染基线。
        _stepQualityMonitor ??= new DataQualityStreamMonitor(DataQualityOptions, step, "Stability");
        var referenceBefore = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase)
        {
            // GetObservedValues 只在环形缓冲区中保存有限值，并在单次遍历中生成独立快照数组，
            // 这里直接持有快照即可：正式采样阶段的新观测不会污染稳定阶段参考基线。
            ["Voltage"] = _stepQualityMonitor.GetObservedValues("Voltage"),
            ["Current"] = _stepQualityMonitor.GetObservedValues("Current"),
            ["Power"] = _stepQualityMonitor.GetObservedValues("Power"),
            ["Frequency"] = _stepQualityMonitor.GetObservedValues("Frequency"),
            ["Pressure"] = _stepQualityMonitor.GetObservedValues("Pressure")
        };

        // 200ms = 采样起始间隔（见 SamplingScheduler）；若工艺确认应答后需保持静默，
        // 应在此处传入 minPostReadGuardMs，而不是保留「固定 200ms 盲等」。
        const int formalSamplingIntervalMs = 200;
        var scheduler = new SamplingScheduler(formalSamplingIntervalMs);

        for (int i = 0; i < count; i++)
        {
            var tick = await scheduler.WaitForNextTickAsync(ct);
            try
            {
                // 三路设备各占独立 COM 口，同一拍内并发读：节拍 = max(200ms, 最慢一路 + 计算)。
                var batch = await ReadSampleBatchAsync(readPressure: true, ct);

                if (batch.SupplyError != null) RethrowPreservingStack(batch.SupplyError);
                var supplyCheck = batch.Supply;
                if (!supplyCheck.Ok)
                {
                    LogMessage?.Invoke($"[Supply] Supply error during sampling: {supplyCheck.ErrorKey}");
                    _lastSampleFailure = SupplyFailureMessage(supplyCheck.ErrorKey);
                    return null;
                }

                if (batch.ElectricError != null) RethrowPreservingStack(batch.ElectricError);
                var elec = batch.Electric;
                if (batch.PressureError != null) RethrowPreservingStack(batch.PressureError);
                var press = batch.Pressure;

                // ⚠️ 读取失败必须显式中止，绝不能当 0 用：VB6 的 Read_CONST211 失败时静默返回 0
                // （modCONST218A.bas:55-89），0 会流入 IEC 计算导致流量/效率/真空度全错并被判 NG 写库。
                if (!elec.HasValue)
                {
                    LogMessage?.Invoke("[Sample] Electric meter read failed (no response or CRC mismatch)");
                    _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                    return null;
                }

                if (!press.HasValue)
                {
                    LogMessage?.Invoke("[Sample] Vacuum meter read failed (no response or unparsable response)");
                    _lastSampleFailure = L("ErrVacuumRead", "Vacuum Read Error - Test Fail");
                    return null;
                }

                var elecNow = elec.Value;
                if (elecNow.Current <= _model.PowerOffResetCurrentA)
                {
                    LogMessage?.Invoke("[Sample] Current dropped during sampling; treating as product power-off");
                    _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                    return null;
                }

                var sampledAt = tick.SampledAt;
                long elapsedMs = (long)Math.Max(0, (sampledAt.UtcDateTime - _currentTestStartedUtc).TotalMilliseconds);
                double pressureFactor = applyShutH ? shutHFactor : 1.0;
                double rawPressure = press.Value;
                double pressure = rawPressure * pressureFactor;
                volts.Add(elecNow.Voltage);
                curs.Add(elecNow.Current);
                pows.Add(elecNow.Power);
                freqs.Add(elecNow.Frequency);
                rawPressures.Add(rawPressure);
                pressures.Add(pressure);

                // 报告原始曲线：保留每个采样点的原始电参数与压力，供事后追溯。
                _currentSamplePoints.Add(new ReportSamplePoint(
                    step,
                    i + 1,
                    elapsedMs,
                    elecNow.Voltage,
                    elecNow.Current,
                    elecNow.Power,
                    elecNow.Frequency,
                    pressure,
                    null));

                double formalFlow = 0;
                double formalEta = 0;
                double formalInletPower = 0;
                double formalHole = TestSteps.HoleSize(_model, step);
                if (formalHole > 0.1)
                {
                    var formalRes = AirParaCalculator.ComputeIec(new IecComputeInput(
                        formalHole, elecNow.Voltage, elecNow.Current, elecNow.Power, pressure,
                        _model.EffectiveTestVoltage,
                        _activeEnvironment.Temperature, _activeEnvironment.Humidity,
                        _activeEnvironment.AtmosphericPressure));
                    formalFlow = formalRes.TestQ_Ls;
                    formalInletPower = formalRes.TestP2;
                    formalEta = AirParaCalculator.RecomputeEta(formalRes.TestP2, elecNow.Power);
                }

                var recorded = RecordTestSample(
                    "Formal", i + 1, elapsedMs,
                    elecNow.Voltage, elecNow.Current, elecNow.Power, elecNow.Frequency,
                    rawPressure, pressure, formalFlow,
                    formalHole > 0.1 ? formalInletPower : null,
                    formalHole > 0.1 ? formalEta : null);
                if (recorded != null) recorded.SampledAt = sampledAt.LocalDateTime;

                // 在线监视（跨稳定/正式阶段的传感器冻结与时间戳检查）
                var onlineFlags = DataQualityIssueFlags.None;
                if (DataQualityOptions.Enabled)
                {
                    onlineFlags |= ObserveStepQuality("Voltage", elecNow.Voltage, sampledAt, elapsedMs);
                    onlineFlags |= ObserveStepQuality("Current", elecNow.Current, sampledAt, elapsedMs);
                    onlineFlags |= ObserveStepQuality("Power", elecNow.Power, sampledAt, elapsedMs);
                    onlineFlags |= ObserveStepQuality("Frequency", elecNow.Frequency, sampledAt, elapsedMs);
                    onlineFlags |= ObserveStepQuality("Pressure", rawPressure, sampledAt, elapsedMs);
                }

                rawSamples.Add((elecNow, rawPressure, pressure, elapsedMs, sampledAt, onlineFlags, recorded));
            }
            finally
            {
                scheduler.MarkTickCompleted();
            }
        }

        var formalTiming = scheduler.Metrics;
        if (formalTiming.OverrunCount > 0)
            LogMessage?.Invoke($"[Sampling] Step '{step}' sampling cadence: {formalTiming.FormatSummary()}");

        if (!DataQualityOptions.Enabled)
        {
            var legacyAvg = new ElectricReading(
                AirParaCalculator.AggregateAverage(volts),
                AirParaCalculator.AggregateAverage(curs),
                AirParaCalculator.AggregateAverage(pows),
                AirParaCalculator.AggregateAverage(freqs));
            return (legacyAvg, pressures);
        }

        var timestamps = new DateTimeOffset[rawSamples.Count];
        var elapsedList = new long[rawSamples.Count];
        for (int i = 0; i < rawSamples.Count; i++)
        {
            timestamps[i] = rawSamples[i].SampledAt;
            elapsedList[i] = rawSamples[i].ElapsedMs;
        }

        DataQualitySeriesResult ProcessSignal(string signal, IReadOnlyList<double> values)
        {
            var reference = referenceBefore.TryGetValue(signal, out var r) && r.Length > 0 ? r : null;
            var result = DataQualityProcessor.ProcessSeries(
                new DataQualitySeriesInput(signal, values)
                {
                    Timestamps = timestamps,
                    ElapsedMs = elapsedList,
                    ReferenceValues = reference
                },
                DataQualityOptions,
                step,
                "Formal");
            foreach (var alarm in result.Alarms) RaiseDataQualityAlarm(alarm);
            return result;
        }

        var voltageResult = ProcessSignal("Voltage", volts);
        var currentResult = ProcessSignal("Current", curs);
        var powerResult = ProcessSignal("Power", pows);
        var frequencyResult = ProcessSignal("Frequency", freqs);
        var pressureResult = ProcessSignal("Pressure", rawPressures);
        var results = new[] { voltageResult, currentResult, powerResult, frequencyResult, pressureResult };

        var stepReport = new DataQualityStepReport { Step = step, Stage = "Formal" };
        stepReport.Series.AddRange(results);

        // 把逐信号评估合并回每个原始样本：原始值不变，处理后值与剔除原因单独保存。
        for (int i = 0; i < rawSamples.Count; i++)
        {
            var item = rawSamples[i];
            var sample = item.Sample;
            if (sample == null) continue;

            var flags = item.OnlineFlags;
            var reasons = new List<string>();
            bool discarded = false;
            foreach (var series in results)
            {
                if (i >= series.Samples.Count) continue;
                var assessment = series.Samples[i];
                flags |= assessment.Issues;
                if (assessment.IsDiscarded) discarded = true;
                if (!string.IsNullOrWhiteSpace(assessment.Reason))
                    reasons.Add(assessment.Reason);
            }

            if (flags != DataQualityIssueFlags.None)
                reasons.Add(flags.ToString());
            string reasonText = string.Join('|', reasons.Distinct(StringComparer.Ordinal));
            sample.DataQualityFlags = flags == DataQualityIssueFlags.None ? string.Empty : flags.ToString();
            sample.Discarded = discarded;
            sample.DiscardReason = discarded ? reasonText : string.Empty;
            sample.Quality = discarded ? "Rejected" : flags == DataQualityIssueFlags.None ? "Ok" : "Abnormal";
            sample.QualityReason = reasonText;

            if (i < voltageResult.Samples.Count)
                sample.ProcessedVoltageV = FiniteOrNull(voltageResult.Samples[i].ProcessedValue);
            if (i < currentResult.Samples.Count)
                sample.ProcessedCurrentA = FiniteOrNull(currentResult.Samples[i].ProcessedValue);
            if (i < powerResult.Samples.Count)
                sample.ProcessedPowerW = FiniteOrNull(powerResult.Samples[i].ProcessedValue);
            if (i < frequencyResult.Samples.Count)
                sample.ProcessedFrequencyHz = FiniteOrNull(frequencyResult.Samples[i].ProcessedValue);
            if (i < pressureResult.Samples.Count)
            {
                double processedRawPressure = pressureResult.Samples[i].ProcessedValue;
                sample.ProcessedPressureKpa = FiniteOrNull(processedRawPressure);
                double factor = applyShutH ? shutHFactor : 1.0;
                sample.ProcessedVacuumKpa = double.IsFinite(processedRawPressure)
                    ? FiniteOrNull(processedRawPressure * factor)
                    : null;
            }
        }

        var invalidSeries = results.Where(x => !x.IsValidJudgement).ToList();
        if (invalidSeries.Count > 0)
        {
            stepReport.IsValidJudgement = false;
            stepReport.InvalidReason = string.Join("; ",
                invalidSeries.Select(x => $"{x.Signal}:{x.InvalidReason}"));
            _currentDataQuality.Steps.Add(stepReport);
            _currentDataQuality.IsValidJudgement = false;
            _currentDataQuality.InvalidReason = string.IsNullOrEmpty(_currentDataQuality.InvalidReason)
                ? stepReport.InvalidReason
                : $"{_currentDataQuality.InvalidReason}; {stepReport.InvalidReason}";
            LogMessage?.Invoke($"[DataQuality] Step '{step}' formal sampling invalid: {stepReport.InvalidReason}");
            RecordTestEvent("DataQuality", "SamplingInvalid", stepReport.InvalidReason, success: false);
            _lastSampleFailure = L("ErrDataQuality", "Sampling data quality invalid - Test Aborted");
            return null;
        }
        _currentDataQuality.Steps.Add(stepReport);

        // 处理后汇总值进入 IEC 计算与判定；原始值仍保留在 TestSample / 归档与报告中。
        var avg = new ElectricReading(
            voltageResult.ProcessedMean,
            currentResult.ProcessedMean,
            powerResult.ProcessedMean,
            frequencyResult.ProcessedMean);

        double vacuumFactor = applyShutH ? shutHFactor : 1.0;
        List<double> processedPressures = new(rawSamples.Count);
        if (DataQualityOptions.FormalMethod == DataQualityMethod.None)
        {
            foreach (var item in rawSamples)
            {
                if (double.IsFinite(item.RawPressure))
                    processedPressures.Add(item.RawPressure * vacuumFactor);
            }
        }
        else
        {
            foreach (double value in pressureResult.AcceptedValues)
            {
                if (double.IsFinite(value))
                    processedPressures.Add(value * vacuumFactor);
            }
        }
        return (avg, processedPressures);
    }
}
