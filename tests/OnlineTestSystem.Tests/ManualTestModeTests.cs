using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 旧版手动测试模式（ManualTest / frmElecInput）行为测试：
/// 不访问电参数仪、开测时人工输入一次电参数、整轮沿用，取消则中止。
/// </summary>
public class ManualTestModeTests
{
    private static VacuumModelSetting BuildModel()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MANUAL",
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = true,
            OpenHosize = 50,
            PHosize = 19,
            QTime = 1,
            EtaTime = 1,
            VacTime = 1,
            RotateVol = 220,
            FlowUnit = FlowUnit.LiterPerSecond,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (string step in new[] { TestSteps.Open, TestSteps.Eta1, TestSteps.Vac })
        {
            var limit = model.GetStepLimit(step);
            limit.PowerLo = 0;
            limit.PowerHi = 5000;
            limit.CurLo = 0;
            limit.CurHi = 50;
            limit.QLo = 0;
            limit.QHi = 500;
            limit.VacLo = 0;
            limit.VacHi = 200;
            limit.P2Lo = 0;
            limit.P2Hi = 5000;
            limit.EfficLo = 0;
            limit.EfficHi = 100;
        }
        return model;
    }

    [Fact]
    public async Task RunSingleTestSequence_ManualMode_UsesManualInputOnceAndNeverReadsMeter()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, TestVoltage = 220 };
        var model = BuildModel();
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        var meter = new CountingElectricMeter();
        var engine = new TestEngine(hw.IO, hw.Pressure, meter, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ManualTestMode = true
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        int promptCount = 0;
        engine.RequestManualElectricInputAsync += () =>
        {
            promptCount++;
            return Task.FromResult<ManualElectricInput?>(new ManualElectricInput(220, 4.0, 0.5));
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0, 0, 0, 0),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(1, promptCount);
        Assert.Equal(0, meter.ReadCount);
        // 旧版 frmElecInput：输入功率 = V × I × PF = 220 × 4 × 0.5 = 440 W，整轮沿用；
        // 落库功率按标准 7.3.7.5 取修正后的 P1 = 440 × Dm^-0.5（环境 20℃/60%/101.3kPa，Vm=额定 220V）。
        double prh = 0.001 * (0.44 - 60 * (2.32 + 0.212 * 20 + 0.00028 * Math.Pow(20, 3)));
        double dM = ((101.3 + prh) / 101.3) * (293.0 / 293.0);
        double expectedPower = Math.Round(440.0 * Math.Pow(dM, -0.5), 1);
        Assert.Equal(expectedPower, record.TestOpenPower, 2);
        Assert.Equal(4, record.TestOpenCurrent, 2);
        Assert.Equal(expectedPower, record.TestVacPower, 2);
        Assert.Equal(4, record.TestVacCurrent, 2);
    }

    [Fact]
    public async Task RunSingleTestSequence_ManualMode_CancelAbortsWithoutTouchingMeter()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, TestVoltage = 220 };
        var model = BuildModel();
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        var meter = new CountingElectricMeter();
        var engine = new TestEngine(hw.IO, hw.Pressure, meter, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ManualTestMode = true
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        int promptCount = 0;
        engine.RequestManualElectricInputAsync += () =>
        {
            promptCount++;
            return Task.FromResult<ManualElectricInput?>(null);
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0, 0, 0, 0),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(1, promptCount);
        Assert.Equal(0, meter.ReadCount);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task MonitorLoop_ManualMode_StartsWithoutMeterAndReturnsToWaitingStartAfterTest()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, TestVoltage = 220 };
        var model = BuildModel();
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        var meter = new CountingElectricMeter();
        var engine = new TestEngine(hw.IO, hw.Pressure, meter, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ManualTestMode = true
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        int promptCount = 0;
        engine.RequestManualElectricInputAsync += () =>
        {
            promptCount++;
            return Task.FromResult<ManualElectricInput?>(new ManualElectricInput(220, 4.0, 0.5));
        };

        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returnedToWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Phase == TestPhase.WaitingStart)
            {
                if (!completed.Task.IsCompleted) waiting.TrySetResult();
                else returnedToWaiting.TrySetResult();
            }
            if (snapshot.Phase == TestPhase.Completed)
                completed.TrySetResult();
        };

        engine.StartMonitor();
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            engine.RequestStart();
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await returnedToWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await engine.StopMonitorAsync();
        }

        Assert.Equal(1, promptCount);
        Assert.Equal(0, meter.ReadCount);
    }

    [Fact]
    public void StartGuard_ManualMode_DoesNotRequireElectricMeterOrSupplyReady()
    {
        var ctx = new TestStartContext
        {
            Phase = TestPhase.WaitingStart,
            ManualTestMode = true,
            DevicesConnected = true,
            IsLiveElectricAvailable = false,
            SupplyReady = false,
            Model = new VacuumModelSetting { ModelName = "GUARD-MANUAL" },
            Calibration = new CalibrationProfile(),
            PreviousUnitCleared = true,
            OutputsSafe = true
        };

        var result = new TestStartGuard().Evaluate(ctx);

        Assert.True(result.Allowed, result.Message);
    }

    private sealed class CountingElectricMeter : IElectricMeter
    {
        public int ReadCount { get; private set; }
        public bool IsConnected => false;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            ReadCount++;
            throw new InvalidOperationException("Manual test mode must not read the electric meter.");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
