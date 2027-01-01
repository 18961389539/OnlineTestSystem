using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 急停输入监视：按下急停（IO 输入 ON）时写日志、通知宿主、停止正在运行的测试并切断输出；
/// 急停有效期间拒绝启动新测试，复位后恢复可启动（不自动续测）。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class EmergencyStopTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task EmergencyStop_DuringTest_StopsTestCutsOutputsLogsAndBlocksStartUntilReset()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel();
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        var logs = new List<string>();
        engine.LogMessage += msg => { lock (logs) logs.Add(msg); };

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stabilizing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failedByEmergency = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snap =>
        {
            if (snap.Phase == TestPhase.WaitingStart) ready.TrySetResult();
            if (snap.Phase == TestPhase.WaitingStabilize) stabilizing.TrySetResult();
            if (snap.Phase == TestPhase.Failed && snap.IsEmergencyStopActive) failedByEmergency.TrySetResult(snap);
        };

        engine.StartMonitor();
        try
        {
            await ready.Task.WaitAsync(Timeout);
            engine.RequestStart();
            await stabilizing.Task.WaitAsync(Timeout);
            Assert.True(engine.IsTesting);

            hw.MockState.Input1Active = true;

            var failed = await failedByEmergency.Task.WaitAsync(Timeout);
            Assert.True(engine.IsEmergencyStopActive);
            await WaitUntilAsync(() => !engine.IsTesting, "test sequence must stop after the emergency stop");
            Assert.False(engine.IsTesting);
            Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
            Assert.True(failed.OutputsSafe);
            Assert.Contains("emergency stop", failed.StepMessage, StringComparison.OrdinalIgnoreCase);

            // 输出必须全部切断：全部线圈 OFF、程控电源 OFF、产品不再带电。
            await WaitUntilAsync(
                () => hw.MockState.GetOutputs().All(on => !on)
                      && !hw.MockState.AcOutputOn
                      && !hw.MockState.PowerSupplyOutputOn
                      && !hw.MockState.CleanerPoweredOn,
                "emergency stop must cut every output and power off the unit");

            lock (logs)
            {
                Assert.Contains(logs, msg => msg.Contains("Emergency stop pressed (input X1)", StringComparison.Ordinal));
            }

            // 急停保持期间拒绝启动，并给出明确原因码。
            engine.RequestStart();
            await WaitUntilAsync(
                () => engine.CurrentSnapshot.StartBlockReasonCode == StartBlockCodes.EmergencyStop,
                "starting a test must be denied while the emergency stop is active");

            // 复位急停：解除锁定，不自动重新开始测试。
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.EmergencyStopChanged += active => { if (!active) released.TrySetResult(); };
            hw.MockState.Input1Active = false;
            await released.Task.WaitAsync(Timeout);

            Assert.False(engine.IsEmergencyStopActive);
            await WaitUntilAsync(
                () => !engine.CurrentSnapshot.IsEmergencyStopActive,
                "snapshot must clear the emergency stop flag after reset");
            lock (logs)
            {
                Assert.Contains(logs, msg => msg.Contains("Emergency stop released (input X1)", StringComparison.Ordinal));
            }

            // 复位后不自动续测；等台架回到等待态后，操作员可以重新启动测试。
            var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.SnapshotUpdated += snap =>
            {
                if (snap.Phase == TestPhase.StartingStep) restarted.TrySetResult();
            };
            await WaitUntilAsync(
                () => engine.CurrentSnapshot.Phase == TestPhase.WaitingStart,
                "bench must return to waiting state after the emergency stop is reset");
            engine.RequestStart();
            await restarted.Task.WaitAsync(Timeout);
        }
        finally
        {
            hw.MockState.Input1Active = false;
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task EmergencyStop_InStandby_UsesConfiguredChannelLogsAndBlocksStart()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            IoChannelMapJson = new IoChannelMapping { EmergencyStop = 4 }.ToJson()
        };
        var model = BuildModel();
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        var engine = CreateEngine(hw, model, settings);
        var logs = new List<string>();
        engine.LogMessage += msg => { lock (logs) logs.Add(msg); };

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        engine.SnapshotUpdated += snap =>
        {
            if (snap.Phase == TestPhase.WaitingStart) ready.TrySetResult();
            if (snap.Phase == TestPhase.StartingStep) Interlocked.Increment(ref starts);
        };
        engine.EmergencyStopChanged += active => { if (active) pressed.TrySetResult(); };

        engine.StartMonitor();
        try
        {
            await ready.Task.WaitAsync(Timeout);

            // 非配置通道（X1）触发不应误报急停。
            hw.MockState.Input1Active = true;
            await Task.Delay(600);
            Assert.False(engine.IsEmergencyStopActive);

            // 按系统设置映射到 X4：X4 ON 才视为急停按下。
            hw.MockState.SetInput(4, true);
            await pressed.Task.WaitAsync(Timeout);
            Assert.True(engine.IsEmergencyStopActive);
            await WaitUntilAsync(
                () => engine.CurrentSnapshot.IsEmergencyStopActive,
                "snapshot must expose the emergency stop state");
            lock (logs)
            {
                Assert.Contains(logs, msg => msg.Contains("Emergency stop pressed (input X4)", StringComparison.Ordinal));
            }

            engine.RequestStart();
            await WaitUntilAsync(
                () => engine.CurrentSnapshot.StartBlockReasonCode == StartBlockCodes.EmergencyStop,
                "start must be denied while the emergency stop is active");
            Assert.Equal(0, Volatile.Read(ref starts));
        }
        finally
        {
            hw.MockState.Input1Active = false;
            hw.MockState.SetInput(4, false);
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public void StartGuard_DeniesWhenEmergencyStopIsActive()
    {
        var guard = new TestStartGuard();
        var result = guard.Evaluate(new TestStartContext
        {
            Phase = TestPhase.WaitingStart,
            EmergencyStopActive = true
        });

        Assert.False(result.Allowed);
        Assert.Equal(StartBlockCodes.EmergencyStop, result.ReasonCode);
    }

    private static TestEngine CreateEngine(HardwareManager hw, VacuumModelSetting model, AppRuntimeSettings settings)
    {
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());
        return engine;
    }

    private static VacuumModelSetting BuildModel() => new()
    {
        ModelName = "TEST-ESTOP",
        EnableOpenTest = true,
        EnableVacTest = false,
        QTime = 30,
        OpenHosize = 50,
        RotateVol = 220
    };

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        DateTime deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out after {Timeout.TotalSeconds:0}s: {because}");
            await Task.Delay(25);
        }
    }
}
