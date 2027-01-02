using System.Diagnostics;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// CT 优化回归：步骤气缸只写变化通道并批量下发；待机供电保持时开测跳过 2s 上电稳定等待。
/// </summary>
public class CycleTimeOptimizationTests
{
    [Fact]
    public async Task Engine_AppliesStepChannels_OnlyWritesChangedCylindersInBatch()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "CT-BATCH",
            MeasurementOnlyMode = true,
            RotateVol = 220,
            OpenHosize = 50,
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableEta2Test = true,
            EnableEta3Test = false,
            EnableVacTest = true,
            QTime = 1,
            EtaTime = 1,
            EtaTime2 = 1,
            VacTime = 1,
            NgTime = 1
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var io = new BatchRecordingIoController(hw.IO);
        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        IoChannelMapping map = hw.MockState.IoMap;
        var cylinders = new HashSet<int>
        {
            map.OpenCylinder, map.EtaCylinder, map.EtaCylinder2, map.EtaCylinder3
        };

        // 复位批次仍包含红/绿灯、供电继电器与四路气缸（安全复位整批下发）；
        // 之后各步骤只下发与本步目标不同的气缸通道，且一步一个批次。
        var stepBatches = io.Batches
            .Where(b => b.Count > 0 && b.All(c => cylinders.Contains(c.Channel)))
            .Select(b => b.ToArray())
            .ToArray();

        Assert.Equal(4, stepBatches.Length);
        // 全开（四孔）：初始化已把四缸全部缩回，Y3 已是 OFF，只写 Y4/Y9/Y10 伸出
        Assert.Equal(new[] { (map.EtaCylinder, true), (map.EtaCylinder2, true), (map.EtaCylinder3, true) }, stepBatches[0]);
        // 效率1：Y9/Y10 已是 ON 保持不动，只切 Y3=ON、Y4=OFF
        Assert.Equal(new[] { (map.OpenCylinder, true), (map.EtaCylinder, false) }, stepBatches[1]);
        // 效率2：Y3 已是 ON、Y10 已是 ON，只切 Y4=ON、Y9=OFF
        Assert.Equal(new[] { (map.EtaCylinder, true), (map.EtaCylinder2, false) }, stepBatches[2]);
        // 全闭：Y3/Y4/Y10 已都是 ON，只补 Y9=ON
        Assert.Equal(new[] { (map.EtaCylinder2, true) }, stepBatches[3]);

        // 除安全复位批次外，不应再出现逐路写气缸的回退。
        Assert.DoesNotContain(io.SingleWrites, c => cylinders.Contains(c.Channel));
        Assert.Equal(4, io.Batches.Count(b => b.Count > 0 && b.All(c => cylinders.Contains(c.Channel))));
        // 最终气路停在最后一步（全闭：四缸全伸出）。
        Assert.True(hw.MockState.OpenCylinderOn);
        Assert.True(hw.MockState.EtaCylinderOn);
        Assert.True(hw.MockState.EtaCylinder2On);
        Assert.True(hw.MockState.EtaCylinder3On);
    }

    [Fact]
    public async Task StandbySupplyKept_AutoStart_SkipsPowerOnSettleDelay()
    {
        await using var hw = new HardwareManager();
        // 物理层仍用 Mock 设备；引擎配置按正式模式（UseMockHardware=false）才会真正执行 PowerOnSettleDelay 分支。
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);
        var model = new VacuumModelSetting
        {
            ModelName = "CT-STANDBY-SETTLE",
            MeasurementOnlyMode = true,
            RotateVol = 220,
            OpenHosize = 50,
            PowerSupplyType = PowerSupplyType.Ac,
            EnableOpenTest = true,
            EnableVacTest = false,
            QTime = 1,
            NgTime = 1,
            PowerOffResetCurrentA = 0.05,
            StartCurrentHoldMs = 100
        };
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = false,
            EnableStandbyProductDetection = true,
            TestVoltage = 220
        };

        var logs = new List<string>();
        var logsGate = new object();
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            PowerOnSettleDelay = TimeSpan.FromSeconds(5)
        };
        engine.LogMessage += message =>
        {
            lock (logsGate) logs.Add(message);
        };

        long startedTicks = 0;
        long completedTicks = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Phase == TestPhase.StartingStep)
                Interlocked.Exchange(ref startedTicks, Stopwatch.GetTimestamp());
            else if (snapshot.Phase == TestPhase.Completed)
            {
                Interlocked.Exchange(ref completedTicks, Stopwatch.GetTimestamp());
                completed.TrySetResult();
            }
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        engine.StartMonitor();
        bool acRelayOnAfterComplete;
        bool acOutputOnAfterComplete;
        try
        {
            // 待机供电闭合交流继电器后 Mock 产品即带电，监控循环会自动开始第一台测试。
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            acRelayOnAfterComplete = hw.MockState.IsOutputOn(hw.MockState.IoMap.AcSupply);
            acOutputOnAfterComplete = hw.MockState.AcOutputOn;
        }
        finally
        {
            await engine.StopMonitorAsync();
        }

        long start = Interlocked.Read(ref startedTicks);
        long end = Interlocked.Read(ref completedTicks);
        Assert.True(start > 0 && end > start, "test must emit StartingStep and Completed snapshots");
        double elapsedSeconds = Stopwatch.GetElapsedTime(start, end).TotalSeconds;
        // 若未跳过 5s 稳定等待，仅开测阶段就会超过 5s；跳过时 QTime=1 的单步测试约 2s 完成。
        Assert.True(elapsedSeconds < 4.0,
            $"standby-kept start must skip PowerOnSettleDelay, elapsed={elapsedSeconds:0.00}s");
        lock (logsGate)
            Assert.Contains(logs, x => x.Contains("Power-on settle delay skipped", StringComparison.Ordinal));
        // 测试结束仍保持待机供电（StopMonitor 之前已记录）。
        Assert.True(acRelayOnAfterComplete);
        Assert.True(acOutputOnAfterComplete);
    }

    /// <summary>记录批量与单路输出写入的转发替身，用于验证引擎只下发变化通道且走批量接口。</summary>
    private sealed class BatchRecordingIoController : IIOController
    {
        private readonly IIOController _inner;
        private readonly object _gate = new();

        public BatchRecordingIoController(IIOController inner) => _inner = inner;

        public List<IReadOnlyList<(int Channel, bool On)>> Batches { get; } = new();
        public List<(int Channel, bool On)> SingleWrites { get; } = new();

        public bool IsConnected => _inner.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => _inner.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => _inner.DisconnectAsync();

        public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
        {
            lock (_gate) SingleWrites.Add((channel, on));
            return _inner.SetChannelAsync(channel, on, ct);
        }

        public Task<bool> SetChannelsAsync(IReadOnlyList<(int Channel, bool On)> changes, CancellationToken ct = default)
        {
            lock (_gate) Batches.Add(changes.ToArray());
            return _inner.SetChannelsAsync(changes, ct);
        }

        public Task<bool> SetAllOffAsync(CancellationToken ct = default) => _inner.SetAllOffAsync(ct);
        public Task<bool> SetAllAsync(bool on, CancellationToken ct = default) => _inner.SetAllAsync(on, ct);
        public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default) => _inner.SetBitmaskAsync(bitmask, ct);
        public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default) => _inner.ReadOutputsAsync(ct);
        public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default) => _inner.ReadInputsAsync(ct);
        public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default)
            => _inner.SetChannelModeAsync(channel, mode, ct);
        public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default)
            => _inner.ReadChannelModeAsync(channel, ct);
        public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default)
            => _inner.SetCommTimeoutAsync(seconds, ct);
        public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default)
            => _inner.SetInputUploadAsync(mode, ct);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
