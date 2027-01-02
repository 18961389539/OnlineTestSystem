using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 原始数据后台持久化：放行只等主记录落库，归档写盘与样本入表走后台队列；
/// Journal 携带原始数据快照，队列未完成/失败时保留 ResultPending 供下次启动重放。
/// 用例按真实节拍等待引擎完成并带墙钟超时，归入计时敏感集合避免并行争用下假超时。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class RawDataBackgroundPersistenceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_bgraw_{Guid.NewGuid():N}");

    public RawDataBackgroundPersistenceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Release_DoesNotWaitForBackgroundRawDataPersistence()
    {
        await using var hw = new HardwareManager();
        var model = BuildModel();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(Path.Combine(_tempDir, "archives"))
        };
        engine.UpdateConfiguration(
            model, FormalSettings(),
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        engine.TestCompletedAsync += _ => Task.CompletedTask;

        var rawStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRaw = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TestRunCompletedAsync += async _ =>
        {
            rawStarted.TrySetResult(true);
            await releaseRaw.Task;
        };

        TestRecord? record;
        try
        {
            // 后台队列故意卡住：旧实现会在收尾里 await 它，这里必须仍然能返回并完成放行。
            record = await engine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3),
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            releaseRaw.TrySetResult(true);
        }

        Assert.NotNull(record);
        await rawStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)); // 后台已开始，且仍卡在 handler 里
        Assert.True(hw.MockState.GreenLightOn, "主记录落库后即放行，不等待原始数据归档/入表");
        Assert.Equal(ReleaseDecision.Allowed, engine.CurrentReleaseDecision);

        await engine.FlushRawDataAsync();
        var data = engine.LastTestRunData;
        Assert.NotNull(data);
        Assert.False(string.IsNullOrWhiteSpace(data!.Run.ArchivePath));
        Assert.True(File.Exists(Path.Combine(_tempDir, "archives", data.Run.ArchivePath)));
        Assert.True(data.Run.ArchiveBytes > 0);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Journal_StaysResultPendingUntilBackgroundRawDataPersisted()
    {
        await using var hw = new HardwareManager();
        var model = BuildModel();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        string journalDir = Path.Combine(_tempDir, "journal");
        var journal = new TestRunJournal(journalDir);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(Path.Combine(_tempDir, "archives")),
            Journal = journal
        };
        engine.UpdateConfiguration(
            model, FormalSettings(),
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        engine.TestCompletedAsync += _ => Task.CompletedTask;

        var rawStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRaw = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TestRunCompletedAsync += async _ =>
        {
            rawStarted.TrySetResult(true);
            await releaseRaw.Task;
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);
        Assert.NotNull(record);
        await rawStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 主记录已保存、绿灯已亮，但后台原始数据还没写完：Journal 不能收口。
        var pending = Assert.Single(journal.GetUnfinished());
        Assert.Equal(TestRunJournalState.ResultPending, pending.State);
        string rawPath = journal.GetEntryPath(pending.RecId);
        Assert.True(File.Exists(rawPath));
        Assert.Contains(record!.RecId, await File.ReadAllTextAsync(rawPath));

        releaseRaw.TrySetResult(true);
        await engine.FlushRawDataAsync();

        Assert.Empty(journal.GetUnfinished());
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Journal_WhenBackgroundRawDataPersistenceFails_KeepsSnapshotForRecovery()
    {
        await using var hw = new HardwareManager();
        var model = BuildModel();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        string journalDir = Path.Combine(_tempDir, "journal");
        var journal = new TestRunJournal(journalDir);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(Path.Combine(_tempDir, "archives")),
            Journal = journal
        };
        engine.UpdateConfiguration(
            model, FormalSettings(),
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        engine.TestCompletedAsync += _ => Task.CompletedTask;
        engine.TestRunCompletedAsync += _ => throw new IOException("synthetic raw-db failure");

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);
        Assert.NotNull(record);
        await engine.FlushRawDataAsync();

        // 明细落库失败：主记录与放行不受影响，但 Journal 必须保留原始数据快照等待下次重放。
        Assert.True(hw.MockState.GreenLightOn);
        var pending = Assert.Single(journal.GetUnfinished());
        Assert.Equal(TestRunJournalState.ResultPending, pending.State);
        Assert.True(File.Exists(journal.GetEntryPath(pending.RecId)));

        var afterRestart = new TestRunJournal(journalDir);
        Assert.Single(afterRestart.GetUnfinished());
        await engine.DisposeAsync();
    }

    private static AppRuntimeSettings FormalSettings() => new()
    {
        UseMockHardware = false,
    };

    private static VacuumModelSetting BuildModel()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "BGRAW-TEST",
            EnableOpenTest = false,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            VacTime = 1,
            RotateVol = 220,
            OpenHosize = 50,
            PHosize = 19,
            OpenPowerLo = 0, OpenPowerHi = 5000,
            OpenCurLo = 0, OpenCurHi = 50,
            QLo = 0, QHi = 1000,
            VacuumLo = 0, VacuumHi = 100,
            P2Lo = 0, P2Hi = 5000,
            EfficLo = 0, EfficHi = 100,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0; limit.PowerHi = 1e6;
            limit.CurLo = 0; limit.CurHi = 1e3;
            limit.QLo = 0; limit.QHi = 1e5;
            limit.VacLo = 0; limit.VacHi = 1e3;
            limit.P2Lo = 0; limit.P2Hi = 1e6;
            limit.EfficLo = 0; limit.EfficHi = 1e6;
        }
        return model;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }
}
