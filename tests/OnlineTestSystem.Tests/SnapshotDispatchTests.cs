using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 快照发布链路：高频实时帧与低频结构快照分离、发布时缓存委托数组。
/// </summary>
public class SnapshotDispatchTests
{
    [Fact]
    public async Task Monitor_LiveTicks_DoNotRepublishStructuralSnapshotEveryTick()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        await hw.ApplySettingsAsync(settings, 220);
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            new VacuumModelSetting { RotateVol = 220 }, settings,
            new CalibrationProfile(), new CalibrationProfile());

        var firstLive = new TaskCompletionSource<LiveSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settledLive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revisions = new List<long>();
        var gate = new object();
        int structural = 0;
        int liveAfterReset = 0;
        bool settling = false;

        engine.SnapshotUpdated += _ =>
        {
            lock (gate)
            {
                if (settling) structural++;
            }
        };
        engine.LiveUpdated += live =>
        {
            lock (gate)
            {
                revisions.Add(live.Revision);
                if (!settling)
                {
                    settling = true;
                    firstLive.TrySetResult(live);
                }
                else if (++liveAfterReset >= 3)
                {
                    settledLive.TrySetResult();
                }
            }
        };

        engine.StartMonitor();
        try
        {
            var first = await firstLive.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(first.IsAvailable);
            Assert.True(first.UpdatedAt is not null);

            await settledLive.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 首帧之后数值/环境都没变：后续实时帧只发轻型 LiveSnapshot，不再复制整份 TestSnapshot。
            Assert.Equal(0, structural);
            Assert.True(revisions.Count >= 4);
            Assert.Equal(revisions.Count, revisions.Distinct().Count());
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task SnapshotUpdated_RefreshesCachedHandlers_WhenSubscribersChange()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        await hw.ApplySettingsAsync(settings, 220);
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var model = new VacuumModelSetting { RotateVol = 220 };

        int first = 0;
        int second = 0;
        Action<TestSnapshot> firstHandler = _ => first++;
        Action<TestSnapshot> throwingHandler = _ =>
        {
            second++;
            throw new InvalidOperationException("synthetic subscriber failure");
        };

        engine.SnapshotUpdated += firstHandler;
        engine.SnapshotUpdated += throwingHandler;

        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        Assert.Equal(1, first);
        Assert.Equal(1, second);
        Assert.Equal(0, engine.CurrentSnapshot.LiveRevision);

        // 退订后缓存的委托数组必须重建，不能继续调用已移除的订阅者；
        // 抛异常的订阅者也不能阻断后续订阅者。
        engine.SnapshotUpdated -= firstHandler;
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        Assert.Equal(1, first);
        Assert.Equal(2, second);
    }
}
