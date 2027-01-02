using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 判定项 NG 立即停机与人工确认：任一步骤产出 NG 判定后不再进入下一步，
/// 切断供电并发布 <see cref="TestPhase.WaitingNgConfirm"/>；操作员确认「结束判 NG」或
/// 「继续剩余步骤」后才继续后续流程。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class NgHoldTests
{
    // 并行测试负载下后台序列线程可能被拖慢；超时只防挂死，不放宽任何业务断言。
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task NgHold_WhenStepHasNg_StopsBeforeRemainingSteps_PowersOffAndEndsAsNgOnConfirm()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(openNg: true, vacNg: false);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        var holdSeen = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.WaitingNgConfirm) holdSeen.TrySetResult(s);
        };

        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
        var hold = await holdSeen.Task.WaitAsync(Timeout);

        // 停机快照：测量 NG、停在第 1 步、仍有剩余步骤可继续。
        Assert.True(engine.IsWaitingNgConfirm);
        Assert.Equal(JudgementStatus.Ng, hold.OverallStatus);
        Assert.Equal(1, hold.StepIndex);
        Assert.Equal(2, hold.TotalSteps);
        Assert.True(hold.CanContinueAfterNgHold);
        Assert.Contains(hold.StepJudgements, j => j.IsNg && j.Step == TestSteps.Open);
        // 停机安全：供电切断、绿灯灭、红灯常亮提示，且测试任务仍挂起等待确认。
        Assert.False(hw.MockState.AcOutputOn);
        Assert.False(hw.MockState.PowerSupplyOutputOn);
        Assert.False(hw.MockState.GreenLightOn);
        Assert.False(hw.MockState.YellowLightOn);
        Assert.True(hw.MockState.RedLightOn);
        // NG 等待确认期间气缸必须是四缸全缩回的安全姿态（所有孔通气），
        // 不能提前摆成下一步「效率1」的气缸组合（Y3/Y9/Y10 堵、Y4 通）。
        Assert.False(hw.MockState.OpenCylinderOn);
        Assert.False(hw.MockState.EtaCylinderOn);
        Assert.False(hw.MockState.EtaCylinder2On);
        Assert.False(hw.MockState.EtaCylinder3On);
        // 模拟硬件下放行原因按统一策略优先报模拟，但无论如何必须禁止放行。
        Assert.Equal(ReleaseDecision.Forbidden, hold.ReleaseDecision);
        Assert.False(run.IsCompleted);

        // 人工确认「结束判 NG」：只接受一次。
        Assert.True(engine.EndTestAsNgAfterHold());
        Assert.False(engine.EndTestAsNgAfterHold());
        Assert.False(engine.IsWaitingNgConfirm);

        var record = await run.WaitAsync(Timeout);
        Assert.NotNull(record);
        Assert.Equal("NG", record!.TestValue);
        Assert.Equal(nameof(TestVerdict.Failed), record.TestVerdict);
        // 剩余的全闭步骤没有执行（判 NG 后不再继续跑）。
        Assert.Equal(0, record.TestVacuum);

        var spec = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(spec);
        Assert.Equal(1, spec!.CompletedStepCount);
        Assert.Equal(2, spec.PlannedStepCount);
        Assert.Equal(nameof(TestVerdict.Failed), spec.TestVerdict);

        Assert.Equal(TestPhase.Completed, engine.CurrentSnapshot.Phase);
        Assert.Equal(JudgementStatus.Ng, engine.CurrentSnapshot.OverallStatus);
        Assert.False(engine.CurrentSnapshot.CanContinueAfterNgHold);
    }

    [Fact]
    public async Task NgHold_ContinueRemainingSteps_RePowersAndRunsRestThenFinalizesNg()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(openNg: true, vacNg: false);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        var holdSeen = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedSeen = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.WaitingNgConfirm) holdSeen.TrySetResult(s);
            if (s.Phase == TestPhase.Completed) completedSeen.TrySetResult(s);
        };

        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
        await holdSeen.Task.WaitAsync(Timeout);

        Assert.True(engine.ContinueAfterNgHold());
        Assert.False(engine.IsWaitingNgConfirm);

        var record = await run.WaitAsync(Timeout);
        Assert.NotNull(record);
        // 已经出现的 NG 仍是总判定 NG；不能因为后续步骤通过而变 OK。
        Assert.Equal("NG", record!.TestValue);
        Assert.Equal(nameof(TestVerdict.Failed), record.TestVerdict);
        // 剩余的全闭步骤在人工确认后确实执行了（已测步骤不重跑）。
        Assert.True(record.TestVacuum > 0, "remaining vacuum step must run after confirmation");

        var spec = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(spec);
        Assert.Equal(2, spec!.CompletedStepCount);
        Assert.Equal(2, spec.PlannedStepCount);
        Assert.Equal(nameof(TestVerdict.Failed), spec.TestVerdict);

        var completed = await completedSeen.Task.WaitAsync(Timeout);
        Assert.Equal(TestPhase.Completed, completed.Phase);
        Assert.False(completed.CanContinueAfterNgHold);
        // 收尾后供电再次切断，不残留上电状态。
        Assert.False(hw.MockState.AcOutputOn);
        Assert.False(hw.MockState.PowerSupplyOutputOn);
    }

    [Fact]
    public async Task NgHold_SecondStepAlsoNg_HoldsAgainAndOnlyCountsNewStepJudgements()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(openNg: true, vacNg: true, enableEta1: true);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        var holds = new List<TestSnapshot>();
        var firstHold = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondHold = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase != TestPhase.WaitingNgConfirm) return;
            lock (holds) holds.Add(s);
            if (holds.Count == 1) firstHold.TrySetResult(s);
            else if (holds.Count == 2) secondHold.TrySetResult(s);
        };

        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
        var hold1 = await firstHold.Task.WaitAsync(Timeout);
        Assert.Equal(1, hold1.StepIndex);
        Assert.True(engine.ContinueAfterNgHold());

        // 第 2 步（效率 1）通过：不能因为第 1 步遗留的 NG 再次停机；第 3 步（全闭）NG 时才再次停机。
        var hold2 = await secondHold.Task.WaitAsync(Timeout);
        Assert.Equal(3, hold2.StepIndex);
        Assert.Equal(3, hold2.TotalSteps);
        Assert.False(hold2.CanContinueAfterNgHold);
        Assert.Contains(hold2.StepJudgements, j => j.IsNg && j.Step == TestSteps.Vac);
        Assert.False(hw.MockState.AcOutputOn);
        Assert.False(hw.MockState.PowerSupplyOutputOn);

        Assert.True(engine.EndTestAsNgAfterHold());
        var record = await run.WaitAsync(Timeout);
        Assert.NotNull(record);
        Assert.Equal("NG", record!.TestValue);
        Assert.Equal(nameof(TestVerdict.Failed), record.TestVerdict);
        Assert.True(record.TestP2 > 0, "efficiency step must have run between the two holds");
        Assert.True(record.TestVacuum > 0, "vacuum step must have run before the second hold");
        var spec = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.Equal(3, spec!.CompletedStepCount);
        Assert.Equal(3, spec.PlannedStepCount);
    }

    [Fact]
    public async Task NgHold_WhenLastStepNg_ContinueIsUnavailableAndEndAsNgCompletes()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildVacOnlyModel(vacNg: true);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        var holdSeen = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.WaitingNgConfirm) holdSeen.TrySetResult(s);
        };

        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
        var hold = await holdSeen.Task.WaitAsync(Timeout);

        Assert.Equal(1, hold.StepIndex);
        Assert.Equal(1, hold.TotalSteps);
        Assert.False(hold.CanContinueAfterNgHold);

        Assert.True(engine.EndTestAsNgAfterHold());
        var record = await run.WaitAsync(Timeout);
        Assert.NotNull(record);
        Assert.Equal("NG", record!.TestValue);
        Assert.Equal(nameof(TestVerdict.Failed), record.TestVerdict);
        Assert.Equal(TestPhase.Completed, engine.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task NgHold_CancelledWhileWaiting_ResetsOutputsAndDoesNotSaveRecord()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(openNg: true, vacNg: false);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        var holdSeen = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.WaitingNgConfirm) holdSeen.TrySetResult(s);
        };

        using var cts = new CancellationTokenSource();
        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), cts.Token);
        await holdSeen.Task.WaitAsync(Timeout);

        cts.Cancel();
        var record = await run.WaitAsync(Timeout);

        Assert.Null(record);
        Assert.False(engine.IsWaitingNgConfirm);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.False(hw.MockState.AcOutputOn);
        Assert.False(hw.MockState.PowerSupplyOutputOn);
        Assert.False(hw.MockState.GreenLightOn);
        Assert.False(engine.EndTestAsNgAfterHold());
        Assert.False(engine.ContinueAfterNgHold());
    }

    [Fact]
    public async Task NgHold_ResolveWithoutPendingHold_ReturnsFalse()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(openNg: false, vacNg: false);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = CreateEngine(hw, model, settings);
        Assert.False(engine.IsWaitingNgConfirm);
        Assert.False(engine.ContinueAfterNgHold());
        Assert.False(engine.EndTestAsNgAfterHold());

        // 正常 OK 流程不应触发停机确认。
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
        Assert.NotNull(record);
        Assert.Equal("OK", record!.TestValue);
        Assert.Equal(TestPhase.Completed, engine.CurrentSnapshot.Phase);
    }

    private static TestEngine CreateEngine(HardwareManager hw, VacuumModelSetting model, AppRuntimeSettings settings)
    {
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        return engine;
    }

    private static VacuumModelSetting BuildModel(bool openNg, bool vacNg, bool enableEta1 = false)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-NG-HOLD",
            EnableOpenTest = true,
            EnableEta1Test = enableEta1,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = true,
            OpenPowerLo = 100,
            OpenPowerHi = 1000,
            QLo = 10,
            QHi = 150,
            OpenCurLo = 1,
            OpenCurHi = 10,
            P2Lo = 20,
            P2Hi = 800,
            EfficLo = 5,
            EfficHi = 90,
            VacuumLo = 2,
            VacuumHi = 40,
            QTime = 1,
            EtaTime = 1,
            EtaTime2 = 0,
            EtaTime3 = 0,
            VacTime = 1,
            OpenHosize = 50,
            PHosize = 19,
            PHosize2 = 0,
            PHosize3 = 0,
            RotateVol = 220,
            FlowUnit = FlowUnit.LiterPerSecond,
            NgTime = 1
        };
        model.EnsureStepLimits();

        // Mock 全开真空度约 0.6 kPa、全闭真空约 5.6 kPa、全闭功率/电流远高于默认上限：
        // 通过限值把「哪一步 NG、哪一步 OK」显式钉死，避免依赖默认值偶然通过。
        var open = model.GetStepLimit(TestSteps.Open);
        open.VacLo = openNg ? 100 : 0;
        open.VacHi = openNg ? 200 : 10;

        var vac = model.GetStepLimit(TestSteps.Vac);
        vac.PowerLo = 0;
        vac.PowerHi = 5000;
        vac.CurLo = 0;
        vac.CurHi = 50;
        vac.VacLo = vacNg ? 100 : 0;
        vac.VacHi = vacNg ? 200 : 200;

        if (enableEta1)
        {
            var eta1 = model.GetStepLimit(TestSteps.Eta1);
            eta1.PowerLo = 0;
            eta1.PowerHi = 5000;
            eta1.CurLo = 0;
            eta1.CurHi = 50;
            eta1.QLo = 0;
            eta1.QHi = 500;
            eta1.VacLo = 0;
            eta1.VacHi = 200;
        }
        return model;
    }

    private static VacuumModelSetting BuildVacOnlyModel(bool vacNg)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-NG-HOLD-VAC",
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
        var vac = model.GetStepLimit(TestSteps.Vac);
        vac.PowerLo = 0;
        vac.PowerHi = 5000;
        vac.CurLo = 0;
        vac.CurHi = 50;
        vac.VacLo = vacNg ? 100 : 0;
        vac.VacHi = vacNg ? 200 : 200;
        return model;
    }
}
