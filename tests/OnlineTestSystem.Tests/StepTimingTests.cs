using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 引擎步骤耗时明细：每次测试按当前配方重建计划时长，步骤执行中/结束后随快照发布实际耗时，
/// 供主页「耗时明细」实时展示与完成后汇总。
/// </summary>
public class StepTimingTests
{
    [Fact]
    public async Task RunSingleTestSequence_PublishesPerStepTimingAndFinalTotal()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TIMING-MOCK",
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = true,
            OpenPowerLo = 0,
            OpenPowerHi = 5000,
            QLo = 0,
            QHi = 500,
            OpenCurLo = 0,
            OpenCurHi = 50,
            VacuumLo = 0,
            VacuumHi = 200,
            QTime = 1,
            VacTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            FlowUnit = FlowUnit.LiterPerSecond,
            NgTime = 1
        };
        model.EnsureStepLimits();
        var openStep = model.GetStepLimit(TestSteps.Open);
        openStep.VacLo = 0;
        openStep.VacHi = 10;
        var vacStep = model.GetStepLimit(TestSteps.Vac);
        vacStep.PowerLo = 0;
        vacStep.PowerHi = 5000;
        vacStep.CurLo = 0;
        vacStep.CurHi = 50;

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "BoxB", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "BoxA", StandardVoltage = 120 });

        var activeSnapshots = new List<TestSnapshot>();
        TestSnapshot? completedSnapshot = null;
        engine.SnapshotUpdated += snap =>
        {
            lock (activeSnapshots)
            {
                if (snap.StepTimings.Any(t => t.IsActive))
                    activeSnapshots.Add(snap);
                if (snap.Phase == TestPhase.Completed)
                    completedSnapshot = snap;
            }
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.NotNull(completedSnapshot);

        var completed = completedSnapshot!;
        Assert.Equal(2, completed.StepTimings.Count);
        Assert.Equal(TestSteps.Open, completed.StepTimings[0].Step);
        Assert.Equal(TestSteps.Vac, completed.StepTimings[1].Step);
        Assert.All(completed.StepTimings, t =>
        {
            Assert.Equal(1, t.PlannedSeconds);
            Assert.True(t.IsCompleted);
            Assert.False(t.IsActive);
            Assert.True(t.ElapsedMs > 0);
            Assert.Equal(StabilityModes.Fixed, t.StabilityMode);
            Assert.False(t.StabilityTimedOut);
        });
        Assert.True(completed.ElapsedMilliseconds > 0);
        Assert.True(completed.ElapsedSeconds >= 1);

        // 步骤执行期间快照就带有进行中步骤明细，界面可实时显示当前步骤已用时间。
        Assert.NotEmpty(activeSnapshots);
        Assert.Contains(activeSnapshots, snap =>
            snap.StepTimings.Any(t => t.IsActive && t.Step == TestSteps.Open && !t.IsCompleted));
    }
}
