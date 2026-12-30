using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 预演计划必须和真实引擎同源：顺序、启用过滤、时长、孔板、通道都不能各算各的，
/// 否则现场照着预演调好的流程，真机跑起来却是另一套。
/// </summary>
public class TestPlanTests
{
    [Fact]
    public void Build_OnlyIncludesEnabledStepsInExecutionOrder()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "PLAN-MODEL",
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            QTime = 3,
            VacTime = 7,
            StepOrder = $"{TestSteps.Vac},{TestSteps.Open}"
        };
        model.EnsureStepLimits();

        var plan = TestPlan.Build(model);

        Assert.Equal(new[] { TestSteps.Vac, TestSteps.Open }, plan.Steps.Select(x => x.Step).ToArray());
        Assert.Equal(new[] { 1, 2 }, plan.Steps.Select(x => x.Order).ToArray());
        Assert.Equal(new[] { 7, 3 }, plan.Steps.Select(x => x.DurationSeconds).ToArray());
        Assert.Equal(10, plan.TotalSeconds);
        // 三个效率档都没跑，但要在「已跳过」里说清楚
        Assert.Equal(3, plan.SkippedSteps.Count);
        Assert.Contains(TestSteps.Eta1, plan.SkippedSteps);
    }

    [Fact]
    public void Channels_MatchLegacyEngineBitForBit()
    {
        // 默认 8 进 8 出接线：Y3 全开气缸、Y4 效率气缸、Y6 绿灯、Y7 红灯。
        // 旧版引擎 1/2/3/4 路的动作逐位映射到 3/4/7/6：
        // Eta2 与 Open 同为 Y3 关 Y4 通；Eta3 会额外动到红灯关、绿灯通。
        Assert.Equal([(3, false), (4, true)], TestSteps.Channels(TestSteps.Open));
        Assert.Equal([(3, true), (4, false)], TestSteps.Channels(TestSteps.Eta1));
        Assert.Equal([(3, false), (4, true)], TestSteps.Channels(TestSteps.Eta2));
        Assert.Equal([(3, false), (4, false), (7, false), (6, true)], TestSteps.Channels(TestSteps.Eta3));
        Assert.Equal([(3, true), (4, true)], TestSteps.Channels(TestSteps.Vac));
    }

    [Fact]
    public void Channels_FollowCustomIoChannelMapping()
    {
        var map = new IoChannelMapping
        {
            OpenCylinder = 1,
            EtaCylinder = 2,
            GreenLight = 3,
            RedLight = 4
        };

        Assert.Equal([(1, false), (2, true)], TestSteps.Channels(TestSteps.Open, map));
        Assert.Equal([(1, true), (2, false)], TestSteps.Channels(TestSteps.Eta1, map));
        Assert.Equal([(1, false), (2, false), (4, false), (3, true)], TestSteps.Channels(TestSteps.Eta3, map));
        Assert.Equal([(1, true), (2, true)], TestSteps.Channels(TestSteps.Vac, map));
    }

    [Fact]
    public void Build_UsesPerStepDurationAndHole()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "PLAN-MODEL-2",
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = true,
            QTime = 2, EtaTime = 4, VacTime = 6,
            OpenHosize = 50, PHosize = 10
        };
        model.EnsureStepLimits();

        var plan = TestPlan.Build(model);

        var open = plan.Steps.Single(x => x.Step == TestSteps.Open);
        var eta1 = plan.Steps.Single(x => x.Step == TestSteps.Eta1);
        var vac = plan.Steps.Single(x => x.Step == TestSteps.Vac);

        Assert.Equal(2, open.DurationSeconds);
        Assert.Equal(50, open.HoleMm);
        Assert.Equal(4, eta1.DurationSeconds);
        Assert.Equal(10, eta1.HoleMm);
        Assert.Equal(6, vac.DurationSeconds);
        Assert.Equal(0, vac.HoleMm);   // 全堵没有孔板
        Assert.Equal(12, plan.TotalSeconds);
    }
}
