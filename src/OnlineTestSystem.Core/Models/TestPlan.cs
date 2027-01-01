namespace OnlineTestSystem.Core.Models;

/// <summary>执行计划里的一步。字段全部来自配方，不接触任何硬件。</summary>
public sealed record TestPlanStep(
    int Order,
    string Step,
    int DurationSeconds,
    double HoleMm,
    IReadOnlyList<(int Channel, bool On)> Channels,
    IReadOnlyList<string> JudgeItems);

/// <summary>
/// 配方的「预演执行计划」：只列真正会跑的步骤，按引擎同样的顺序与开关过滤。
///
/// 存在的意义是给现场调试用：改完顺序后先确认「机器到底会按什么次序、什么气路跑」，
/// 不必先拿一台真机去试。所有参数（顺序、时长、孔板、通道、判定项）都从
/// <see cref="TestSteps"/> 与 <see cref="ModelStepLimit"/> 读，与 TestEngine 同源。
/// </summary>
public sealed record TestPlan(
    IReadOnlyList<TestPlanStep> Steps,
    IReadOnlyList<string> SkippedSteps,
    int TotalSeconds)
{
    public static TestPlan Build(VacuumModelSetting model, IoChannelMapping? ioMap = null)
    {
        var steps = new List<TestPlanStep>();
        var skipped = new List<string>();
        int total = 0;

        foreach (var step in model.EffectiveStepOrder)
        {
            if (!model.IsStepEnabled(step))
            {
                skipped.Add(step);
                continue;
            }

            var duration = TestSteps.Duration(model, step);
            total += duration;
            var limit = model.GetStepLimit(step);

            steps.Add(new TestPlanStep(
                steps.Count + 1,
                step,
                duration,
                TestSteps.HoleSize(model, step),
                TestSteps.Channels(step, model, ioMap),
                // 仅测量模式引擎不产生任何判定（JudgeIf 直接返回 NotTested），计划也不能声称有判定项。
                model.MeasurementOnlyMode
                    ? Array.Empty<string>()
                    : TestSteps.ItemOrder.Where(limit.IsJudged).ToList()));
        }

        return new TestPlan(steps, skipped, total);
    }
}
