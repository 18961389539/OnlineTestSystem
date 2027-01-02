using System.Diagnostics;
using System.Reflection;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 待机监控按运行状态调整轮询频率：状态周期、环境慢刷新、通信退避与恢复、
/// 错误日志合并、无变化不重复通知、页面隐藏暂停非必要显示。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class MonitorPollingTests
{
    [Fact]
    public void PollingOptions_NormalizeAndResolveIntervals_KeepSafetyBounds()
    {
        MonitorPollingOptions defaults = MonitorPollingOptions.Default.Normalized();
        Assert.InRange(defaults.StandbyIntervalMs, 250, 500);
        Assert.InRange(defaults.WaitingPowerOnIntervalMs, 100, 250);
        Assert.InRange(defaults.PowerOffResetIntervalMs, 100, 250);
        Assert.InRange(defaults.SafetyIntervalMs, 100, 250);
        Assert.InRange(defaults.EnvironmentRefreshMs, 2000, 5000);
        Assert.InRange(defaults.DisplayIntervalMs, 200, 500);

        // 安全相关周期不允许被调慢到 250ms 以上；其余按建议区间钳制。
        var clamped = new MonitorPollingOptions
        {
            StandbyIntervalMs = 9999,
            WaitingPowerOnIntervalMs = 1,
            PowerOffResetIntervalMs = 5000,
            SafetyIntervalMs = 5000,
            EnvironmentRefreshMs = 100,
            DisplayIntervalMs = 9999,
            FailureInitialBackoffMs = 100,
            FailureMaxBackoffMs = 99999
        }.Normalized();

        Assert.Equal(500, clamped.StandbyIntervalMs);
        Assert.Equal(100, clamped.WaitingPowerOnIntervalMs);
        Assert.Equal(250, clamped.PowerOffResetIntervalMs);
        Assert.Equal(250, clamped.SafetyIntervalMs);
        Assert.Equal(2000, clamped.EnvironmentRefreshMs);
        Assert.Equal(500, clamped.DisplayIntervalMs);
        Assert.Equal(1000, clamped.FailureInitialBackoffMs);
        Assert.Equal(5000, clamped.FailureMaxBackoffMs);

        Assert.Equal(1000, defaults.FailureBackoffMs(1));
        Assert.Equal(2000, defaults.FailureBackoffMs(2));
        Assert.Equal(4000, defaults.FailureBackoffMs(3));
        Assert.Equal(5000, defaults.FailureBackoffMs(4));
        Assert.Equal(5000, defaults.FailureBackoffMs(20));

        Assert.Equal(defaults.StandbyIntervalMs, defaults.ResolveIntervalMs(MonitorPollingState.Standby));
        Assert.Equal(defaults.WaitingPowerOnIntervalMs, defaults.ResolveIntervalMs(MonitorPollingState.WaitingPowerOn));
        Assert.Equal(defaults.PowerOffResetIntervalMs, defaults.ResolveIntervalMs(MonitorPollingState.PowerOffReset));
        Assert.Equal(defaults.SafetyIntervalMs, defaults.ResolveIntervalMs(MonitorPollingState.SafetyHold));

        // 环境刷新既受 2~5s 配置约束，又必须低于质量监视器时间戳过期阈值（留 20% 余量）。
        Assert.Equal(3000, defaults.EffectiveEnvironmentRefreshMs(5000));
        Assert.Equal(4000, (defaults with { EnvironmentRefreshMs = 5000 }).EffectiveEnvironmentRefreshMs(5000));
        Assert.Equal(2400, defaults.EffectiveEnvironmentRefreshMs(3000));
        Assert.Equal(250, defaults.EffectiveEnvironmentRefreshMs(100));
    }

    [Fact]
    public void ErrorLogCoalescer_MergesRepeatedErrors_AndSummarizesRecovery()
    {
        var lines = new List<string>();
        var log = new MonitorErrorLogCoalescer(lines.Add, repeatWindowMs: 1000);
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        log.Report("electric", "Electric meter read failed: io timeout", t0);
        log.Report("electric", "Electric meter read failed: io timeout", t0.AddMilliseconds(100));
        log.Report("electric", "Electric meter read failed: io timeout", t0.AddMilliseconds(200));
        Assert.Single(lines);

        // 合并窗口（1s）到期后输出累计次数，而不是每个重试拍各写一条。
        log.Report("electric", "Electric meter read failed: io timeout", t0.AddMilliseconds(1100));
        Assert.Equal(2, lines.Count);
        Assert.Contains("repeated 4 times", lines[1]);

        log.Recover("electric", "Electric meter read recovered", t0.AddMilliseconds(2000));
        Assert.Equal(3, lines.Count);
        Assert.Contains("recovered", lines[2]);
        Assert.Contains("failures=4", lines[2]);

        log.Recover("electric", "Electric meter read recovered", t0.AddMilliseconds(2100));
        Assert.Equal(3, lines.Count);

        log.Report("environment", "Environment read failed: crc", t0.AddMilliseconds(3000));
        log.Report("environment", "Environment read failed: crc", t0.AddMilliseconds(3100));
        log.Flush();
        Assert.Equal(5, lines.Count);
        Assert.Contains("still failing", lines[4]);
        Assert.Contains("2 attempts", lines[4]);
    }

    [Fact]
    public async Task Monitor_IdleStandbyUsesSlowCadence_WhileWaitingPowerOffKeepsSafetyCadence()
    {
        MonitorPollingOptions options = new()
        {
            StandbyIntervalMs = 500,
            PowerOffResetIntervalMs = 250,
            DisplayIntervalMs = 250
        };

        double idleAverage;
        await using (var h = await CreateHarnessAsync(options, new ElectricReading(220, 0, 0, 50), enableEnvironment: false))
        {
            h.Engine.StartMonitor();
            await WaitUntilAsync(() => h.Meter.ReadCount >= 4, TimeSpan.FromSeconds(5));
            await h.Engine.StopMonitorAsync();

            List<double> gaps = GapsMs(h.Meter.GetReadTicks());
            Assert.True(gaps.Count >= 3, $"expected at least 3 poll intervals, got {gaps.Count}");
            idleAverage = gaps.Take(3).Average();
            Assert.InRange(idleAverage, 380, 900);
        }

        // 断电复位判据依赖每次电流读取；该状态必须保持 ≤250ms 的安全节拍，不得被待机降频拖慢。
        await using (var h = await CreateHarnessAsync(
                           new MonitorPollingOptions
                           {
                               StandbyIntervalMs = 500,
                               PowerOffResetIntervalMs = 250,
                               DisplayIntervalMs = 250
                           },
                           new ElectricReading(220, 0, 0, 50),
                           enableEnvironment: false,
                           startHoldMs: 60000))
        {
            SetPrivateField(h.Engine, "_waitingPowerOffAfterTest", true);
            h.Engine.StartMonitor();
            await WaitUntilAsync(() => h.Meter.ReadCount >= 4, TimeSpan.FromSeconds(5));
            await h.Engine.StopMonitorAsync();

            List<double> gaps = GapsMs(h.Meter.GetReadTicks());
            Assert.True(gaps.Count >= 3, $"expected at least 3 safety poll intervals, got {gaps.Count}");
            double powerOffAverage = gaps.Take(3).Average();
            Assert.InRange(powerOffAverage, 140, 460);
            Assert.True(powerOffAverage <= idleAverage - 80,
                $"power-off polling ({powerOffAverage:0}ms) must be faster than standby ({idleAverage:0}ms)");
        }
    }

    [Fact]
    public async Task Monitor_IdleWithPowerPresent_UsesPowerDetectCadence()
    {
        var options = new MonitorPollingOptions
        {
            StandbyIntervalMs = 500,
            WaitingPowerOnIntervalMs = 100,
            DisplayIntervalMs = 250
        };
        await using var h = await CreateHarnessAsync(options, new ElectricReading(220, 3.45, 690, 50), enableEnvironment: false);
        h.Engine.StartMonitor();
        await WaitUntilAsync(() => h.Meter.ReadCount >= 5, TimeSpan.FromSeconds(5));
        await h.Engine.StopMonitorAsync();

        List<double> gaps = GapsMs(h.Meter.GetReadTicks());
        Assert.True(gaps.Count >= 4, $"expected at least 4 poll intervals, got {gaps.Count}");
        double average = gaps.Take(4).Average();
        Assert.True(average < 400, $"power-present idle polling should be faster than standby, got {average:0}ms");
    }

    [Fact]
    public async Task Monitor_StandbyAutoDetectionArmed_UsesFastPowerDetectCadence()
    {
        var options = new MonitorPollingOptions
        {
            StandbyIntervalMs = 500,
            WaitingPowerOnIntervalMs = 100,
            PowerOffResetIntervalMs = 250,
            DisplayIntervalMs = 250
        };
        await using var h = await CreateHarnessAsync(
            options, new ElectricReading(220, 0, 0, 50), enableEnvironment: false, enableStandby: true);
        h.Engine.StartMonitor();
        await WaitUntilAsync(() => h.Meter.ReadCount >= 7, TimeSpan.FromSeconds(8));
        await h.Engine.StopMonitorAsync();

        List<long> ticks = h.Meter.GetReadTicks().ToList();
        List<double> gaps = GapsMs(ticks.Skip(Math.Max(0, ticks.Count - 4)).ToList());
        double average = gaps.Average();
        // 待机接入自动开测已布防且待机供电保持时，插入检测按 WaitingPowerOnIntervalMs 快周期轮询，而不是 500ms 无产品待机周期。
        Assert.True(average < 350, $"armed standby detection should poll fast, average gap={average:0}ms");
    }

    [Fact]
    public async Task Monitor_EnvironmentUsesSlowRefresh_AndUnchangedStateDoesNotRepeatStructuralUiNotify()
    {
        MonitorPollingOptions options = new()
        {
            StandbyIntervalMs = 500,
            EnvironmentRefreshMs = 2000,
            DisplayIntervalMs = 250
        };
        await using var h = await CreateHarnessAsync(options, new ElectricReading(220, 0, 0, 50), enableEnvironment: true);

        int structural = 0;
        h.Engine.SnapshotUpdated += _ => Interlocked.Increment(ref structural);

        h.Engine.StartMonitor();
        await WaitUntilAsync(() => h.Meter.ReadCount >= 2, TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => h.Sensor.ReadCount >= 1, TimeSpan.FromSeconds(5));

        // 电表数值与状态都没变：后续拍不再重复发结构快照（实时帧仍按显示周期发）。
        // 留一拍显示周期让首次环境通知落定再取基线——满负载下首阶段耗时不可假设，
        // 不能赌 2s 环境刷新点不会落在观察窗口内。
        await Task.Delay(300);
        int structuralBaseline = Volatile.Read(ref structural);
        int sensorReadsAtBaseline = h.Sensor.ReadCount;

        // 环境 2s 慢刷新：等下一次传感器读取落地（基线相对等待，负载只会拉大间隔）。
        await WaitUntilAsync(
            () => h.Sensor.ReadCount >= sensorReadsAtBaseline + 1,
            TimeSpan.FromSeconds(5));
        IReadOnlyList<long> envTicks = h.Sensor.GetReadTicks();
        Assert.True(envTicks.Count >= 2);
        double envGap = GapMs(envTicks[^2], envTicks[^1]);
        Assert.True(envGap >= 1700, $"environment refresh happened too early: {envGap:0}ms");

        // 即使重新读传感器，数值内容相同也不重复通知结构状态。
        Assert.Equal(structuralBaseline, Volatile.Read(ref structural));

        await h.Engine.StopMonitorAsync();

        // 电表读取次数远多于环境读取次数，证明环境没有跟着电表节拍读串口。
        Assert.True(h.Meter.ReadCount >= h.Sensor.ReadCount * 2,
            $"meter={h.Meter.ReadCount} sensor={h.Sensor.ReadCount}");
    }

    [Fact]
    public async Task Monitor_CommunicationFailureBacksOff_CoalescesLogs_AndRecoversToNormalCadence()
    {
        MonitorPollingOptions options = new()
        {
            StandbyIntervalMs = 500,
            FailureInitialBackoffMs = 1000,
            FailureMaxBackoffMs = 5000,
            ErrorLogRepeatWindowMs = 30000
        };
        await using var h = await CreateHarnessAsync(options, new ElectricReading(220, 0, 0, 50), enableEnvironment: false);
        h.Meter.Fail = true;

        var logs = new List<string>();
        var logGate = new object();
        h.Engine.LogMessage += message =>
        {
            lock (logGate) logs.Add(message);
        };
        int unavailableSnapshots = 0;
        int unavailableLives = 0;
        h.Engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.IsLiveElectricAvailable == false)
                Interlocked.Increment(ref unavailableSnapshots);
        };
        h.Engine.LiveUpdated += live =>
        {
            if (live.IsAvailable == false)
                Interlocked.Increment(ref unavailableLives);
        };

        h.Engine.StartMonitor();
        try
        {
            // 连续两次失败：重试间隔按 1s 退避，但相同错误日志与不可用状态只通知一次。
            // 第二次失败的通知由轮询循环异步发出，满负载下可能拖过固定延迟——
            // 先轮询等待落定，再观察固定窗口内不重复（负向断言仍需固定等待）。
            await WaitUntilAsync(() => h.Meter.ReadCount >= 2, TimeSpan.FromSeconds(3));
            await WaitUntilAsync(() =>
                    Volatile.Read(ref unavailableSnapshots) >= 1 &&
                    Volatile.Read(ref unavailableLives) >= 1,
                TimeSpan.FromSeconds(2));
            await WaitUntilAsync(() =>
            {
                lock (logGate) return logs.Count(x => x.Contains("Electric meter read failed")) >= 1;
            }, TimeSpan.FromSeconds(2));
            await Task.Delay(150);
            Assert.Equal(1, Volatile.Read(ref unavailableSnapshots));
            Assert.Equal(1, Volatile.Read(ref unavailableLives));
            lock (logGate)
                Assert.Equal(1, logs.Count(x => x.Contains("Electric meter read failed")));

            // 故障恢复：下一次成功读取后回到正常待机周期，并输出一条恢复日志。
            h.Meter.Fail = false;
            await WaitUntilAsync(() => h.Meter.ReadCount >= 4, TimeSpan.FromSeconds(5));

            List<long> ticks = h.Meter.GetReadTicks().ToList();
            double firstRetryGap = GapMs(ticks[0], ticks[1]);
            double secondRetryGap = GapMs(ticks[1], ticks[2]);
            double recoveryGap = GapMs(ticks[2], ticks[3]);
            Assert.InRange(firstRetryGap, 800, 6000);
            Assert.InRange(secondRetryGap, 1500, 8000); // 第二次失败后按 2s 退避（负载只拉大间隔）
            Assert.True(secondRetryGap > firstRetryGap, "backoff must double after the second failure");
            Assert.True(recoveryGap < 1500,
                $"after recovery normal standby cadence must resume immediately (gap={recoveryGap:0}ms)");
            lock (logGate)
            {
                Assert.Contains(logs, x => x.Contains("Electric meter read recovered"));
                Assert.Equal(1, logs.Count(x => x.Contains("Electric meter read failed")));
            }
        }
        finally
        {
            await h.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task Monitor_HiddenDisplayPausesLiveNotifications_ButKeepsPolling_AndResumesImmediately()
    {
        var options = new MonitorPollingOptions
        {
            StandbyIntervalMs = 250,
            DisplayIntervalMs = 200
        };
        await using var h = await CreateHarnessAsync(options, new ElectricReading(220, 0, 0, 50), enableEnvironment: false);

        int liveCount = 0;
        h.Engine.LiveUpdated += _ => Interlocked.Increment(ref liveCount);

        h.Engine.StartMonitor();
        try
        {
            await WaitUntilAsync(() => Volatile.Read(ref liveCount) > 0, TimeSpan.FromSeconds(3));
            h.Engine.SetLiveDisplayActive(false);
            Assert.False(h.Engine.IsLiveDisplayActive);

            // 让关闭前已在途的一拍落定，再记录基线。
            await Task.Delay(350);
            int liveBaseline = Volatile.Read(ref liveCount);
            int readsBaseline = h.Meter.ReadCount;

            await Task.Delay(1000);
            Assert.True(h.Meter.ReadCount >= readsBaseline + 2,
                $"hidden display must keep polling meter (reads {readsBaseline}→{h.Meter.ReadCount})");
            Assert.Equal(liveBaseline, Volatile.Read(ref liveCount));

            h.Engine.SetLiveDisplayActive(true);
            Assert.True(h.Engine.IsLiveDisplayActive);
            // 恢复显示时不等下一个完整节拍，立即补发最新实时帧。
            await WaitUntilAsync(() => Volatile.Read(ref liveCount) > liveBaseline, TimeSpan.FromSeconds(1));
            Assert.True(Volatile.Read(ref liveCount) > liveBaseline);
        }
        finally
        {
            await h.Engine.StopMonitorAsync();
        }
    }

    private static async Task<MonitorHarness> CreateHarnessAsync(
        MonitorPollingOptions options,
        ElectricReading reading,
        bool enableEnvironment,
        int startHoldMs = 250,
        bool enableStandby = false)
    {
        var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            EnableStandbyProductDetection = enableStandby,
            TestVoltage = 220
        };
        await hw.ApplySettingsAsync(settings, 220);
        var meter = new RecordingElectricMeter(reading);
        var sensor = new RecordingTempHumiSensor();
        var engine = new TestEngine(hw.IO, hw.Pressure, meter, sensor, hw.PowerSupply, hw.AcPowerSource);
        engine.MonitorPolling = options;
        var model = new VacuumModelSetting
        {
            ModelName = "MONITOR-POLLING",
            RotateVol = 220,
            PowerSupplyType = PowerSupplyType.Ac,
            StartCurrentHoldMs = startHoldMs,
            // 环境仪表是否启用由配方环境数据要求决定：允许默认值 = 不启用传感器
            EnvironmentRequirementMode = enableEnvironment
                ? EnvironmentRequirement.RequireMeasured
                : EnvironmentRequirement.AllowFallback
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        return new MonitorHarness(hw, engine, meter, sensor);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Condition not met within {timeout.TotalMilliseconds:0}ms.");
            await Task.Delay(20);
        }
    }

    private static List<double> GapsMs(IReadOnlyList<long> ticks)
    {
        var gaps = new List<double>(Math.Max(0, ticks.Count - 1));
        for (int i = 1; i < ticks.Count; i++)
            gaps.Add(GapMs(ticks[i - 1], ticks[i]));
        return gaps;
    }

    private static double GapMs(long earlier, long later)
        => Stopwatch.GetElapsedTime(earlier, later).TotalMilliseconds;

    private static void SetPrivateField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                          ?? throw new InvalidOperationException($"Field {name} not found.");
        field.SetValue(target, value);
    }

    private sealed class MonitorHarness(
        HardwareManager hw,
        TestEngine engine,
        RecordingElectricMeter meter,
        RecordingTempHumiSensor sensor) : IAsyncDisposable
    {
        public HardwareManager Hardware { get; } = hw;
        public TestEngine Engine { get; } = engine;
        public RecordingElectricMeter Meter { get; } = meter;
        public RecordingTempHumiSensor Sensor { get; } = sensor;

        public async ValueTask DisposeAsync()
        {
            await Engine.StopMonitorAsync();
            await Hardware.DisposeAsync();
            await Meter.DisposeAsync();
            await Sensor.DisposeAsync();
        }
    }

    private sealed class RecordingElectricMeter(ElectricReading reading) : IElectricMeter
    {
        private readonly object _gate = new();
        private readonly List<long> _readTicks = new();
        private ElectricReading _reading = reading;

        public bool Fail { get; set; }
        public bool IsConnected => true;

        public int ReadCount
        {
            get { lock (_gate) return _readTicks.Count; }
        }

        public IReadOnlyList<long> GetReadTicks()
        {
            lock (_gate) return _readTicks.ToArray();
        }

        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            lock (_gate) _readTicks.Add(Stopwatch.GetTimestamp());
            if (Fail)
                return Task.FromException<ElectricReading?>(new InvalidOperationException("Read failed."));
            return Task.FromResult<ElectricReading?>(_reading);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingTempHumiSensor : ITempHumiSensor
    {
        private readonly object _gate = new();
        private readonly List<long> _readTicks = new();

        public bool IsConnected => true;

        public int ReadCount
        {
            get { lock (_gate) return _readTicks.Count; }
        }

        public IReadOnlyList<long> GetReadTicks()
        {
            lock (_gate) return _readTicks.ToArray();
        }

        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
        {
            lock (_gate) _readTicks.Add(Stopwatch.GetTimestamp());
            return Task.FromResult<EnvironmentReading?>(new EnvironmentReading(
                20.0, 60.0, 101.3, "Sensor", EnvironmentDataQuality.Measured));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
