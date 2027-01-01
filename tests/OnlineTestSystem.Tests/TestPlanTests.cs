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
    public void Channels_AreCylinderOnlyAndNeverTouchReleaseLights()
    {
        // 默认接线：Y3 全开气缸、Y4 效率1气缸、Y9 效率2气缸、Y10 效率3气缸、Y6 绿灯、Y7 红灯。
        // 四只缸均为堵孔缸（true = 伸出 = 堵孔）：每个工况只留目标孔通气，其余三孔堵住；Vac 四只全堵。
        Assert.Equal([(3, false), (4, true), (9, true), (10, true)], TestSteps.Channels(TestSteps.Open));
        Assert.Equal([(3, true), (4, false), (9, true), (10, true)], TestSteps.Channels(TestSteps.Eta1));
        Assert.Equal([(3, true), (4, true), (9, false), (10, true)], TestSteps.Channels(TestSteps.Eta2));
        Assert.Equal([(3, true), (4, true), (9, true), (10, false)], TestSteps.Channels(TestSteps.Eta3));
        Assert.Equal([(3, true), (4, true), (9, true), (10, true)], TestSteps.Channels(TestSteps.Vac));

        foreach (string step in TestSteps.All)
            Assert.DoesNotContain(TestSteps.Channels(step), c => c.Channel is 5 or 6 or 7);
    }

    [Fact]
    public void Channels_ForTwoHoleModel_UseActualY3Y4Combination()
    {
        // 两孔位实机（未启用效率2/3，只用 Y3/Y4）：
        // 全开 = Y3 OFF + Y4 OFF；效率1 = Y3 ON + Y4 ON；全闭 = Y3 ON + Y4 OFF。
        // 实机实测真空度：全开(0.255) < 效率1(13.4) < 全闭(16.6) kPa。
        var model = new VacuumModelSetting
        {
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true
        };
        Assert.True(TestSteps.UsesTwoHoleCylinders(model));
        Assert.Equal([(3, false), (4, false)], TestSteps.Channels(TestSteps.Open, model));
        Assert.Equal([(3, true), (4, true)], TestSteps.Channels(TestSteps.Eta1, model));
        Assert.Equal([(3, true), (4, false)], TestSteps.Channels(TestSteps.Vac, model));

        var map = new IoChannelMapping { OpenCylinder = 11, EtaCylinder = 12 };
        Assert.Equal([(11, false), (12, false)], TestSteps.Channels(TestSteps.Open, model, map));
        Assert.Equal([(11, true), (12, true)], TestSteps.Channels(TestSteps.Eta1, model, map));
        Assert.Equal([(11, true), (12, false)], TestSteps.Channels(TestSteps.Vac, model, map));

        // 启用效率2/3 即四缸机型，继续使用四缸堵孔组合。
        var fourHole = new VacuumModelSetting
        {
            EnableOpenTest = true, EnableEta1Test = true, EnableEta2Test = true, EnableEta3Test = true, EnableVacTest = true
        };
        Assert.False(TestSteps.UsesTwoHoleCylinders(fourHole));
        Assert.Equal([(3, false), (4, true), (9, true), (10, true)], TestSteps.Channels(TestSteps.Open, fourHole));
        Assert.Equal([(3, true), (4, true), (9, true), (10, true)], TestSteps.Channels(TestSteps.Vac, fourHole));
    }

    [Fact]
    public void Build_PlanChannelsFollowTwoHoleOrFourHoleLayout()
    {
        var twoHole = new VacuumModelSetting
        {
            EnableOpenTest = true, EnableEta1Test = true, EnableEta2Test = false, EnableEta3Test = false, EnableVacTest = true
        };
        twoHole.EnsureStepLimits();
        var plan2 = TestPlan.Build(twoHole);
        Assert.Equal([(3, false), (4, false)], plan2.Steps.Single(s => s.Step == TestSteps.Open).Channels);
        Assert.Equal([(3, true), (4, true)], plan2.Steps.Single(s => s.Step == TestSteps.Eta1).Channels);
        Assert.Equal([(3, true), (4, false)], plan2.Steps.Single(s => s.Step == TestSteps.Vac).Channels);

        var fourHole = new VacuumModelSetting
        {
            EnableOpenTest = true, EnableEta1Test = true, EnableEta2Test = true, EnableEta3Test = true, EnableVacTest = true
        };
        fourHole.EnsureStepLimits();
        var plan4 = TestPlan.Build(fourHole);
        Assert.Equal([(3, false), (4, true), (9, true), (10, true)], plan4.Steps.Single(s => s.Step == TestSteps.Open).Channels);
        Assert.Equal([(3, true), (4, true), (9, true), (10, true)], plan4.Steps.Single(s => s.Step == TestSteps.Vac).Channels);
    }

    [Fact]
    public void Channels_FollowCustomIoChannelMapping()
    {
        var map = new IoChannelMapping
        {
            OpenCylinder = 11,
            EtaCylinder = 12,
            GreenLight = 13,
            RedLight = 14
        };

        // 效率2/3 沿用默认 Y9/Y10
        Assert.Equal([(11, false), (12, true), (9, true), (10, true)], TestSteps.Channels(TestSteps.Open, map));
        Assert.Equal([(11, true), (12, false), (9, true), (10, true)], TestSteps.Channels(TestSteps.Eta1, map));
        Assert.Equal([(11, true), (12, true), (9, false), (10, true)], TestSteps.Channels(TestSteps.Eta2, map));
        Assert.Equal([(11, true), (12, true), (9, true), (10, false)], TestSteps.Channels(TestSteps.Eta3, map));
        Assert.Equal([(11, true), (12, true), (9, true), (10, true)], TestSteps.Channels(TestSteps.Vac, map));

        foreach (string step in TestSteps.All)
            Assert.DoesNotContain(TestSteps.Channels(step, map), c => c.Channel is 13 or 14 or 5);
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

    [Fact]
    public void Build_MeasurementOnlyMode_HasNoJudgeItems()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "PLAN-MEASURE-ONLY",
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = true,
            MeasurementOnlyMode = true
        };
        model.EnsureStepLimits();

        var plan = TestPlan.Build(model);

        Assert.Equal(3, plan.Steps.Count);
        Assert.All(plan.Steps, step => Assert.Empty(step.JudgeItems));
    }

    [Fact]
    public void Build_JudgeItems_FollowCanonicalOrderAndRecipeSelection()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "PLAN-ITEMS",
            EnableOpenTest = true,
            EnableVacTest = false
        };
        model.EnsureStepLimits();
        // 显式只判两项，且逆序填写；计划仍应按规范顺序输出
        model.GetStepLimit(TestSteps.Open).JudgedItems =
            $"{JudgeItemKeys.Power},{JudgeItemKeys.Flow}";

        var plan = TestPlan.Build(model);

        var open = Assert.Single(plan.Steps);
        Assert.Equal(new[] { JudgeItemKeys.Power, JudgeItemKeys.Flow }, open.JudgeItems);
    }
}
