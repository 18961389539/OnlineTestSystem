using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 可扩展测试步骤接口：内置步骤通过 ITestStep 分发，宿主可注入自定义步骤覆盖或新增，
/// 预留的泄漏/转速/温升步骤以骨架形式注册且默认不进入配方。
/// </summary>
public class TestStepExtensibilityTests
{
    [Fact]
    public async Task DefaultRegistry_ContainsBuiltInAndReservedSteps()
    {
        await using var hw = new HardwareManager();
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);

        Assert.Contains(TestSteps.Open, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.Eta1, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.Eta2, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.Eta3, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.Vac, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.Leakage, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.MotorSpeed, engine.RegisteredStepIds);
        Assert.Contains(TestSteps.TemperatureRise, engine.RegisteredStepIds);

        // 预留步骤尚未接入配方/界面/数据库，不能混入可配置步骤清单
        Assert.DoesNotContain(TestSteps.Leakage, TestSteps.All);
        Assert.DoesNotContain(TestSteps.MotorSpeed, TestSteps.All);
        Assert.DoesNotContain(TestSteps.TemperatureRise, TestSteps.All);
    }

    [Fact]
    public void EfficiencyTestStep_RejectsNonEfficiencyStepId()
    {
        var ex = Assert.Throws<ArgumentException>(() => new EfficiencyTestStep(TestSteps.Open));
        Assert.Contains(TestSteps.Open, ex.Message);
    }

    [Fact]
    public async Task ReservedSteps_ExecuteFailsWithClearMessage()
    {
        var context = new TestContext
        {
            Model = new VacuumModelSetting(),
            Calibration = new CalibrationProfile(),
            Environment = new EnvironmentReading(20, 60, 101.3),
            Record = new TestRecord(),
            IoMap = IoChannelMapping.Default,
            StartedAt = DateTime.UtcNow,
            TotalSteps = 1
        };

        ITestStep[] reserved =
        {
            new LeakageTestStep(),
            new MotorSpeedTestStep(),
            new TemperatureRiseTestStep()
        };

        foreach (var step in reserved)
        {
            var result = await step.ExecuteAsync(context, CancellationToken.None);
            Assert.False(result.Success);
            Assert.Contains(step.StepId, result.ErrorMessage);
            Assert.Contains("not configured", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task CustomStep_CanReplaceBuiltInStepWithoutChangingEngine()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-STEP-EXT",
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            NgTime = 1
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var custom = new CustomOpenStep();
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi,
            hw.PowerSupply, hw.AcPowerSource,
            steps: new ITestStep[] { custom });
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(1, custom.ExecutionCount);
        Assert.Equal(123.45, record.TestQ);
        Assert.Equal("OK", record.TestValue);
        Assert.Equal(TestPhase.Completed, engine.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task CustomStep_WithNewIdIsRegistered()
    {
        await using var hw = new HardwareManager();
        var custom = new CustomOpenStep(stepId: "CustomNewStep");
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi,
            hw.PowerSupply, hw.AcPowerSource,
            steps: new ITestStep[] { custom });

        Assert.Contains("CustomNewStep", engine.RegisteredStepIds);
    }

    private sealed class CustomOpenStep : ITestStep
    {
        public CustomOpenStep(string stepId = TestSteps.Open) => StepId = stepId;

        public string StepId { get; }

        public int ExecutionCount { get; private set; }

        public Task<StepResult> ExecuteAsync(TestContext context, CancellationToken cancellationToken)
        {
            ExecutionCount++;
            context.Record.TestQ = 123.45;
            // v3.8：自定义步骤也必须产生引擎可核对的判定项，否则终态按“缺失判定项”处理。
            var limits = context.Model.GetStepLimit(TestSteps.Open);
            context.JudgeIf(limits, JudgeItemKeys.Power, 0, limits.PowerLo, limits.PowerHi);
            context.JudgeIf(limits, JudgeItemKeys.Current, 0, limits.CurLo, limits.CurHi);
            context.JudgeIf(limits, JudgeItemKeys.Flow, 0, limits.QLo, limits.QHi);
            context.JudgeIf(limits, JudgeItemKeys.Vacuum, 0, limits.VacLo, limits.VacHi);
            return Task.FromResult(StepResult.Ok());
        }
    }
}
