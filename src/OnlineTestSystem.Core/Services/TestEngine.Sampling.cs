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
    /// 一拍采样的设备读数批次：电表 / 真空计各占独立 COM 口，必须并发读。
    /// 旧版电压口径下采样期间不再监控程控电源电压容差，只读电表与真空计。
    /// 每路异常单独捕获，由调用方按电表 → 真空计的优先级判定。
    /// </summary>
    private readonly record struct SampleBatch(
        ElectricReading? Electric,
        Exception? ElectricError,
        double? Pressure,
        Exception? PressureError);

    private async Task<SampleBatch> ReadSampleBatchAsync(bool readPressure, CancellationToken ct)
    {
        // 手动测试模式不读电参数仪，直接取本轮人工输入值；信号源只有真空度。
        var electricTask = ManualTestMode
            ? Task.FromResult<(ElectricReading? Value, Exception? Error)>((_manualElectricReading, null))
            : CaptureDeviceReadAsync(() => _electric.ReadAsync(ct), ct);
        var pressureTask = readPressure
            ? CaptureDeviceReadAsync(() => _pressure.ReadPressureAsync(ct), ct)
            : Task.FromResult<(double? Value, Exception? Error)>((null, null));

        await Task.WhenAll(electricTask, pressureTask).ConfigureAwait(false);

        var (electric, electricError) = await electricTask.ConfigureAwait(false);
        var (pressure, pressureError) = await pressureTask.ConfigureAwait(false);

        return new SampleBatch(electric, electricError, pressure, pressureError);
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
    /// 把一拍空气参数计算结果换算成主页实时曲线使用的风量/真空度（当前配方单位，与最终判定/记录同口径）：
    /// 全开步骤风量乘 KOpenQ（与全开测量一致），效率档风量按公式直接换算；真空度取密度/电压修正后的 CorrectH。
    /// 全闭无孔板时风量恒为 0。
    /// </summary>
    private (double Flow, double Vacuum) BuildLiveFlowVacuum(
        IecComputeResult result, double holeSizeMm)
    {
        double flow = 0;
        if (holeSizeMm > 0.1)
        {
            double rawFlow = string.Equals(_currentStepId, TestSteps.Open, StringComparison.OrdinalIgnoreCase)
                ? CalibrationMath.ApplyFlow(_activeCalibration, result.TestQ_Ls, result.TestQ_M3Min, _model.FlowUnit)
                : FlowUnitConverter.FromLitersPerSecond(result.TestQ_Ls, _model.FlowUnit);
            flow = CalibrationMath.RoundFlow(rawFlow);
        }

        double vacuum = CalibrationMath.RoundVacuum(
            CalibrationMath.ApplyVacuum(result.CorrectH, _model.VacuumUnit));
        return (flow, vacuum);
    }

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

        if (!EnvironmentPolicyEvaluator.UsesEnvironmentSensor(_model))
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
        // 手动测试模式与旧版一致：电参数固定为人工输入值，不做自适应稳定判定。
        if (!ManualTestMode && _model.AdaptiveStabilityEnabled && _model.IsAdaptiveStabilityEnabledFor(_currentStepId))
            return await WaitPhaseAdaptiveAsync(label, targetSeconds, startedAt, ct);

        // 配方时间按整步总时长约定：稳定等待 targetSeconds-1 秒，随后正式采样（5 次×200ms）约 1 秒。
        // 要满足 GB/T 38048.2-2021 / IEC 62885-2 调节后稳定 15 s 再记录，步骤时间应配置为 16 s。
        int waitSec = Math.Max(1, targetSeconds - 1);
        // 稳定等待按 1 秒起始间隔调度：每拍只用「1s 减去读表/记录耗时」的剩余时间等待，
        // 不再把串口读表耗时叠加到每一秒上（旧写法是 读表耗时 + Task.Delay(1000)）。
        // 最后一拍后仍等到第 waitSec 个整秒边界，保证稳定等待总时长不缩短、正式采样起点不提前。
        var scheduler = new SamplingScheduler(1000);
        for (int i = 0; i < waitSec; i++)
        {
            await scheduler.WaitForNextTickAsync(ct);
            try
            {
                // 旧版电压口径：稳压阶段不监控电压容差（电压偏差只记录，不中止），
                // 只检查电表通讯与产品是否下电（电流低于复位阈值）。
                var batch = await ReadSampleBatchAsync(readPressure: false, ct);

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
                // 手动测试模式没有实时电流，输入值不参与掉电判定，也不能当作实时值时序做冻结/漂移告警。
                if (!ManualTestMode && elecNow.Current <= _model.PowerOffResetCurrentA)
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
                if (!ManualTestMode)
                {
                    qualityFlags |= ObserveStepQuality("Voltage", elecNow.Voltage, sampledAt, elapsedMs);
                    qualityFlags |= ObserveStepQuality("Current", elecNow.Current, sampledAt, elapsedMs);
                    qualityFlags |= ObserveStepQuality("Power", elecNow.Power, sampledAt, elapsedMs);
                    qualityFlags |= ObserveStepQuality("Frequency", elecNow.Frequency, sampledAt, elapsedMs);
                }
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
                    LiveElectric = elecNow,
                    // 固定稳定等待按旧口径不读压力表，实时风量/真空度留空（曲线留缺口，不沿用上一步旧值）
                    LiveFlow = null,
                    LiveVacuum = null
                });
            }
            finally
            {
                scheduler.MarkTickCompleted();
            }
        }
        // 与旧流程一致：稳定等待占用满 waitSec 秒（最后一个 1 秒节拍）后才开始正式采样。
        await scheduler.WaitForNextTickAsync(ct);
        scheduler.MarkTickCompleted();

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

    /// <summary>连续稳定采样停止后缓存的最后 5 拍结果：随后 CollectSamplesAsync 直接复用，不再额外采一轮。</summary>
    private PendingAdaptiveTailFormal? _pendingAdaptiveTailFormal;

    private readonly record struct ContinuousStableSample(
        ElectricReading Elec,
        double RawPressure,
        double Pressure,
        double FlowLps,
        double? InletPowerW,
        double? EfficiencyPct,
        long ElapsedSinceStartMs,
        DateTimeOffset SampledAt,
        TestSample? Recorded);

    private readonly record struct RawFormalSample(
        ElectricReading Elec,
        double RawPressure,
        double Pressure,
        long ElapsedMs,
        DateTimeOffset SampledAt,
        DataQualityIssueFlags OnlineFlags,
        TestSample? Sample);

    private readonly record struct PendingAdaptiveTailFormal(
        string Step,
        int Count,
        double ShutHFactor,
        bool ApplyShutH,
        CollectedSamples Samples);

    /// <summary>
    /// 连续稳定采样（自适应模式）：气缸动作后立即按配置间隔连续采电参数与真空度；
    /// 完整稳定窗口 + 最近 5 点也稳定且达到最小等待后立即停止；始终不稳定则采到设定上限时间后停止。
    /// 停止时取最后 5 个采样点改标为 Formal，走与普通正式采样相同的数据质量/平均值/判定链路并缓存给 CollectSamplesAsync 复用。
    /// </summary>
    private async Task<bool> WaitPhaseAdaptiveAsync(
        string label, int targetSeconds, DateTime startedAt, CancellationToken ct)
    {
        var options = StabilityOptions.FromModel(_model);
        // 连续模式不再单独留 1 秒正式采样：上限取「配方步骤设定时间」与自适应最大等待的较小值；
        // 若始终不稳定，到设定时间停止并取最后 5 点，耗时与原「稳定等待 + 正式采样」总时长一致。
        int stepDurationMs = Math.Max(1, targetSeconds) * 1000;
        int maxWaitMs = Math.Min(options.MaxWaitMs, stepDurationMs);
        maxWaitMs = Math.Max(1, maxWaitMs);
        int minWaitMs = Math.Min(options.MinWaitMs, maxWaitMs);
        int intervalMs = Math.Max(1, options.SamplingIntervalMs);
        const int tailSize = AirParaCalculator.LegacyReadCount; // 最后 5 个采样结果作为正式样本

        var stability = new AdaptiveStabilitySession(options, _testVoltage);
        var tailOptions = options with { WindowSize = tailSize };
        var tailAnalyzer = new StabilityAnalyzer(tailOptions, _testVoltage);
        var scheduler = new SamplingScheduler(intervalMs);
        var pendingTail = new Queue<ContinuousStableSample>(tailSize + 1);

        double hole = TestSteps.HoleSize(_model, _currentStepId);
        double stepHoleFactor = CalibrationMath.ResolveHoleFactor(_activeCalibration, hole);
        double pressureFactor = stepHoleFactor;

        int elapsedMs = 0;
        bool stable = false;
        bool timedOut = false;
        int sampleCount = 0;
        StabilityEvaluation? tailEvaluation = null;

        while (true)
        {
            // 只补目标起始间隔的剩余时间；超时兜底但尚未凑满最后 5 点时允许立即补采。
            int remainingBeforeTick = Math.Max(0, maxWaitMs - elapsedMs);
            if (elapsedMs >= maxWaitMs && pendingTail.Count < tailSize)
                remainingBeforeTick = 0;
            var tick = await scheduler.WaitForNextTickAsync(ct, maxDelayMs: remainingBeforeTick);
            try
            {
                // 旧版口径：电压偏差不在采样期间中止，稳定阶段只读电表与真空度。
                var batch = await ReadSampleBatchAsync(readPressure: true, ct);
                if (batch.ElectricError != null) RethrowPreservingStack(batch.ElectricError);
                var elec = batch.Electric;
                if (!elec.HasValue)
                {
                    LogMessage?.Invoke("[Wait] Electric meter read failed (no response or CRC mismatch)");
                    _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
                    return false;
                }

                var elecNow = elec.Value;
                if (!ManualTestMode && elecNow.Current <= _model.PowerOffResetCurrentA)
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

                double pressureKpa = press.Value * pressureFactor;
                double flowLs = 0;
                double efficiencyPct = 0;
                double inletPowerW = 0;
                // 即使全闭（hole = 0）也计算一次，供主页真空度曲线使用修正后的 CorrectH；
                // 风量/吸入功率/效率仍只在有孔板时进入稳定判定（与原来一致）。
                var res = AirParaCalculator.Compute(new IecComputeInput(
                    hole, elecNow.Voltage, elecNow.Current, elecNow.Power, pressureKpa,
                    _model.EffectiveTestVoltage,
                    _activeEnvironment.Temperature, _activeEnvironment.Humidity,
                    _activeEnvironment.AtmosphericPressure,
                    OrificePlateThicknessMm: _model.OrificePlateThicknessMm), _model.Standard);
                if (hole > 0.1)
                {
                    flowLs = res.TestQ_Ls;
                    inletPowerW = res.TestP2;
                    efficiencyPct = res.TestEta;
                }
                var (liveFlow, liveVacuum) = BuildLiveFlowVacuum(res, hole);

                var stabilitySample = new StabilitySample(
                    elecNow.Voltage, elecNow.Current, elecNow.Power, pressureKpa, flowLs, efficiencyPct);
                stability.AddSample(stabilitySample);
                // 最近 5 点单独做同阈值稳定性校验：确保停止时取用的 5 个结果全部落在稳定区内。
                tailAnalyzer.AddSample(stabilitySample);
                if (tailAnalyzer.TryEvaluate(out var tailEval))
                    tailEvaluation = tailEval;
                sampleCount++;
                elapsedMs = (int)Math.Round(tick.ElapsedSinceStartMs);
                var sampledAtAdaptive = tick.SampledAt;
                long elapsedSinceStartMs = (long)Math.Max(0,
                    (sampledAtAdaptive.UtcDateTime - _currentTestStartedUtc).TotalMilliseconds);
                // 连续采样阶段也记录转速样本（最终取最后一拍，与旧版正式采样尾拍口径一致）。
                CaptureRpmForSample();

                var adaptiveRecorded = RecordTestSample(
                    "Stability", sampleCount,
                    elapsedSinceStartMs,
                    elecNow.Voltage, elecNow.Current, elecNow.Power, elecNow.Frequency,
                    press.Value, pressureKpa, flowLs,
                    hole > 0.1 ? inletPowerW : null,
                    hole > 0.1 ? efficiencyPct : null);
                if (adaptiveRecorded != null) adaptiveRecorded.SampledAt = sampledAtAdaptive.LocalDateTime;

                pendingTail.Enqueue(new ContinuousStableSample(
                    elecNow, press.Value, pressureKpa, flowLs,
                    hole > 0.1 ? inletPowerW : null,
                    hole > 0.1 ? efficiencyPct : null,
                    elapsedSinceStartMs, sampledAtAdaptive, adaptiveRecorded));

                // 超出最近 5 点的样本才进入稳定阶段质量监视基线：
                // 这样最后 5 点的质量监控/参考基线仍由正式处理链路负责，与「稳定等待 + 正式采样」口径一致且不重复观测。
                if (pendingTail.Count > tailSize)
                {
                    var old = pendingTail.Dequeue();
                    var oldFlags = ObserveContinuousQuality(old);
                    ApplyQualityFlagsToSample(old.Recorded, oldFlags);
                }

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
                    LiveElectric = elecNow,
                    LiveFlow = liveFlow,
                    LiveVacuum = liveVacuum
                });

                bool tailStable = pendingTail.Count >= tailSize
                                  && tailEvaluation is { IsStable: true };
                if (stability.IsStable && tailStable && elapsedMs >= minWaitMs)
                {
                    stable = true;
                    break;
                }

                if (elapsedMs >= maxWaitMs && pendingTail.Count >= tailSize)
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

        // 冻结稳定阶段（前 N-5 点）的参考基线，再把最后 5 点送入正式质量处理链路。
        _stepQualityMonitor ??= new DataQualityStreamMonitor(DataQualityOptions, _currentStepId, "Stability");
        var referenceBefore = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Voltage"] = _stepQualityMonitor.GetObservedValues("Voltage"),
            ["Current"] = _stepQualityMonitor.GetObservedValues("Current"),
            ["Power"] = _stepQualityMonitor.GetObservedValues("Power"),
            ["Frequency"] = _stepQualityMonitor.GetObservedValues("Frequency"),
            ["Pressure"] = _stepQualityMonitor.GetObservedValues("Pressure")
        };

        var tail = pendingTail.ToArray();
        var rawFormal = new List<RawFormalSample>(tail.Length);
        for (int i = 0; i < tail.Length; i++)
        {
            var item = tail[i];
            var onlineFlags = ObserveContinuousQuality(item);
            if (item.Recorded != null)
            {
                // 最后 5 拍就是本步骤的正式样本：直接改标为 Formal，避免原始数据里同一拍重复落两条。
                item.Recorded.Stage = "Formal";
                item.Recorded.Sequence = i + 1;
                item.Recorded.Quality = "Ok";
                item.Recorded.QualityReason = string.Empty;
                item.Recorded.DataQualityFlags = string.Empty;
                item.Recorded.Discarded = false;
                item.Recorded.DiscardReason = string.Empty;
            }
            _currentSamplePoints.Add(new ReportSamplePoint(
                _currentStepId,
                i + 1,
                item.ElapsedSinceStartMs,
                item.Elec.Voltage,
                item.Elec.Current,
                item.Elec.Power,
                item.Elec.Frequency,
                item.Pressure,
                null));
            rawFormal.Add(new RawFormalSample(
                item.Elec, item.RawPressure, item.Pressure,
                item.ElapsedSinceStartMs, item.SampledAt, onlineFlags, item.Recorded));
        }

        var formal = FinalizeFormalSamples(_currentStepId, rawFormal, applyShutH: true, pressureFactor, referenceBefore);
        if (formal == null) return false;
        _pendingAdaptiveTailFormal = new PendingAdaptiveTailFormal(
            _currentStepId, tailSize, pressureFactor, ApplyShutH: true, formal.Value);

        var metrics = stability.LastEvaluation?.Metrics;
        _currentStabilityResults.Add(new StepStabilityResult(
            _currentStepId,
            stable ? StabilityModes.AdaptiveStable : StabilityModes.AdaptiveTimeout,
            IsStable: stable,
            TimedOut: timedOut,
            ElapsedMs: elapsedMs,
            SampleCount: sampleCount,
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
            LogMessage?.Invoke($"[Stability] Step '{_currentStepId}' stable after {elapsedMs} ms ({sampleCount} samples)");
        else
        {
            LogMessage?.Invoke($"[Stability] Step '{_currentStepId}' not stable within {maxWaitMs} ms ({sampleCount} samples) - marked unstable");
            var lastSample = rawFormal[^1].Sample;
            if (lastSample != null)
            {
                lastSample.Quality = "Abnormal";
                lastSample.QualityReason = "StabilityTimeout";
            }
            RecordTestEvent("DataQuality", "StabilityTimeout",
                $"Step '{_currentStepId}' not stable within {maxWaitMs} ms ({sampleCount} samples)", success: false);
        }

        return true;
    }

    /// <summary>对连续采样点做在线数据质量观测（电参数 + 真空度）；DataQuality 关闭时为空操作。</summary>
    private DataQualityIssueFlags ObserveContinuousQuality(in ContinuousStableSample sample)
    {
        var flags = DataQualityIssueFlags.None;
        if (!ManualTestMode)
        {
            flags |= ObserveStepQuality("Voltage", sample.Elec.Voltage, sample.SampledAt, sample.ElapsedSinceStartMs);
            flags |= ObserveStepQuality("Current", sample.Elec.Current, sample.SampledAt, sample.ElapsedSinceStartMs);
            flags |= ObserveStepQuality("Power", sample.Elec.Power, sample.SampledAt, sample.ElapsedSinceStartMs);
            flags |= ObserveStepQuality("Frequency", sample.Elec.Frequency, sample.SampledAt, sample.ElapsedSinceStartMs);
        }
        flags |= ObserveStepQuality("Pressure", sample.RawPressure, sample.SampledAt, sample.ElapsedSinceStartMs);
        return flags;
    }

    private async Task<CollectedSamples?> CollectSamplesAsync(
        string step,
        int count,
        double shutHFactor,
        bool applyShutH,
        CancellationToken ct)
    {
        // 连续稳定采样模式：上一阶段已经取最后 5 拍作为正式样本并完成质量处理，这里直接复用，不再单独采一轮。
        if (_pendingAdaptiveTailFormal is { } pending
            && string.Equals(pending.Step, step, StringComparison.OrdinalIgnoreCase)
            && pending.Count == count
            && pending.ApplyShutH == applyShutH
            && Math.Abs(pending.ShutHFactor - shutHFactor) < 1e-12)
        {
            _pendingAdaptiveTailFormal = null;
            return pending.Samples;
        }
        _pendingAdaptiveTailFormal = null;

        // 旧版手动测试模式把 ReadCount 设为 1：电参数固定为人工输入值，每孔只取一次真空度读数。
        if (ManualTestMode) count = 1;

        var rawSamples = new List<RawFormalSample>(count);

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
                // 旧版口径：正式采样期间不因电压超容差中止，只读电表与真空计。
                var batch = await ReadSampleBatchAsync(readPressure: true, ct);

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
                if (!ManualTestMode && elecNow.Current <= _model.PowerOffResetCurrentA)
                {
                    LogMessage?.Invoke("[Sample] Current dropped during sampling; treating as product power-off");
                    _lastSampleFailure = L("ErrPowerOff", "Power Off - Test Fail");
                    return null;
                }

                // 老程序 ReadDatas：每一拍正式采样把当前后台转速记入本孔 RPM 数组，最终取最后一拍。
                CaptureRpmForSample();

                var sampledAt = tick.SampledAt;
                long elapsedMs = (long)Math.Max(0, (sampledAt.UtcDateTime - _currentTestStartedUtc).TotalMilliseconds);
                double pressureFactor = applyShutH ? shutHFactor : 1.0;
                double rawPressure = press.Value;
                double pressure = rawPressure * pressureFactor;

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
                // 全闭步骤也计算一次，供实时真空度曲线取修正后的 CorrectH。
                var formalRes = AirParaCalculator.Compute(new IecComputeInput(
                    formalHole, elecNow.Voltage, elecNow.Current, elecNow.Power, pressure,
                    _model.EffectiveTestVoltage,
                    _activeEnvironment.Temperature, _activeEnvironment.Humidity,
                    _activeEnvironment.AtmosphericPressure,
                    OrificePlateThicknessMm: _model.OrificePlateThicknessMm), _model.Standard);
                if (formalHole > 0.1)
                {
                    formalFlow = formalRes.TestQ_Ls;
                    formalInletPower = formalRes.TestP2;
                    formalEta = formalRes.TestEta;
                }
                var (liveFlow, liveVacuum) = BuildLiveFlowVacuum(formalRes, formalHole);
                // 正式采样只有 5 拍 200ms，原来仅落原始数据不推界面；这里同步发布轻量实时帧，
                // 让主页实时曲线在固定稳定等待结束后的正式采样段也能画出风量/真空度。
                PublishLive(elecNow, DateTimeOffset.Now, true, CurrentSnapshot.ElapsedSeconds,
                    liveFlow, liveVacuum, notify: IsLiveDisplayActive);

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
                    if (!ManualTestMode)
                    {
                        onlineFlags |= ObserveStepQuality("Voltage", elecNow.Voltage, sampledAt, elapsedMs);
                        onlineFlags |= ObserveStepQuality("Current", elecNow.Current, sampledAt, elapsedMs);
                        onlineFlags |= ObserveStepQuality("Power", elecNow.Power, sampledAt, elapsedMs);
                        onlineFlags |= ObserveStepQuality("Frequency", elecNow.Frequency, sampledAt, elapsedMs);
                    }
                    onlineFlags |= ObserveStepQuality("Pressure", rawPressure, sampledAt, elapsedMs);
                }

                rawSamples.Add(new RawFormalSample(
                    elecNow, rawPressure, pressure, elapsedMs, sampledAt, onlineFlags, recorded));
            }
            finally
            {
                scheduler.MarkTickCompleted();
            }
        }

        var formalTiming = scheduler.Metrics;
        if (formalTiming.OverrunCount > 0)
            LogMessage?.Invoke($"[Sampling] Step '{step}' sampling cadence: {formalTiming.FormatSummary()}");

        return FinalizeFormalSamples(step, rawSamples, applyShutH, shutHFactor, referenceBefore);
    }

    /// <summary>
    /// 正式样本的统一收尾：数据质量处理、剔除/处理后值回填、去极值平均与压力列表生成。
    /// 普通固定等待后的 5 拍正式采样与连续稳定采样复用的最后 5 拍都走这一份实现，保证判定口径一致。
    /// </summary>
    private CollectedSamples? FinalizeFormalSamples(
        string step,
        IReadOnlyList<RawFormalSample> rawSamples,
        bool applyShutH,
        double shutHFactor,
        IReadOnlyDictionary<string, double[]> referenceBefore)
    {
        int count = rawSamples.Count;
        var volts = new List<double>(count);
        var curs = new List<double>(count);
        var pows = new List<double>(count);
        var freqs = new List<double>(count);
        var rawPressures = new List<double>(count);
        var pressures = new List<double>(count);
        foreach (var sample in rawSamples)
        {
            volts.Add(sample.Elec.Voltage);
            curs.Add(sample.Elec.Current);
            pows.Add(sample.Elec.Power);
            freqs.Add(sample.Elec.Frequency);
            rawPressures.Add(sample.RawPressure);
            pressures.Add(sample.Pressure);
        }

        // 手动测试模式只有单次人工电参数（ReadCount=1），不套用多拍统计质量控制，
        // 与旧版直接取原始读数一致；否则单样本会因 MinValidSamples=2 被误判为无效。
        if (!DataQualityOptions.Enabled || ManualTestMode)
        {
            var legacyAvg = AggregateLegacyElectric(volts, curs, pows, freqs);
            // 旧版计算口径：每孔 TestVolt 取最后一拍原始瞬时电压，而不是平均值。
            double legacyLastVoltage = volts.Count > 0 ? volts[^1] : 0;
            return new CollectedSamples(legacyAvg, pressures, legacyLastVoltage);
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

        // 进入 IEC 计算与判定的电参数汇总按老程序 GetAverageTestHandP 口径：
        // TestPower = 去极值平均；TestVolt/TestCurrent/TestFreq = 最后一拍原始瞬时值。
        // DataQuality 的 ProcessedMean 仍保留在质量报告中供质量分析使用。
        var avg = AggregateLegacyElectric(volts, curs, pows, freqs);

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
        // 旧版计算口径：取最后一拍原始瞬时电压作为本孔 TestVolt（不取均值、不取处理后值）。
        double lastVoltage = rawSamples.Count > 0 ? rawSamples[^1].Elec.Voltage : 0;
        return new CollectedSamples(avg, processedPressures, lastVoltage);
    }

    /// <summary>
    /// 老程序 GetAverageTestHandP 的电参数汇总：
    /// TestPower 与 TestH 一样做去极值平均（≤3 个直接平均，>3 个去掉一最大一最小）；
    /// TestVolt / TestCurrent / TestFreq 取最后一拍瞬时读数（RPM 同样取最后一拍）。
    /// </summary>
    private static ElectricReading AggregateLegacyElectric(
        IReadOnlyList<double> volts,
        IReadOnlyList<double> curs,
        IReadOnlyList<double> pows,
        IReadOnlyList<double> freqs)
        => new(
            volts.Count > 0 ? volts[^1] : 0,
            curs.Count > 0 ? curs[^1] : 0,
            AirParaCalculator.LegacyTrimmedAverage(pows),
            freqs.Count > 0 ? freqs[^1] : 0);
}
