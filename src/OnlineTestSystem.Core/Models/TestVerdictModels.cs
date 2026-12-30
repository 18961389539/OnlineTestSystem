namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 测试终态判定（测量维度，v3.8）。与放行维度独立：
/// <list type="bullet">
/// <item><see cref="NotTested"/>：仅测量模式，未产生任何有效判定，必须显示“仅测量”，不得输出 OK。</item>
/// <item><see cref="Passed"/>：计划步骤全部完成、配置判定项全部产生且均为 OK。</item>
/// <item><see cref="Failed"/>：判定项产生且至少一项 NG。</item>
/// <item><see cref="Invalid"/>：存在 NaN / Infinity 或不可用测量值。</item>
/// <item><see cref="Incomplete"/>：计划步骤/判定项未完成，包括申报值所需步骤未执行。</item>
/// <item><see cref="EquipmentError"/>：设备读取/动作失败导致无法形成有效测量。</item>
/// </list>
/// </summary>
public enum TestVerdict
{
    NotTested = 0,
    Passed = 1,
    Failed = 2,
    Invalid = 3,
    Incomplete = 4,
    EquipmentError = 5
}

/// <summary>测试终态原因码；与界面资源键分离，避免把本地化文案写进记录。</summary>
public static class TestVerdictReasonCodes
{
    public const string None = "";
    public const string Passed = "VerdictPassed";
    public const string MeasurementFailed = "VerdictMeasurementFailed";
    public const string MeasurementOnly = "VerdictMeasurementOnly";
    public const string InvalidMeasurement = "VerdictInvalidMeasurement";
    public const string MissingJudgement = "VerdictMissingJudgement";
    public const string PlannedStepsIncomplete = "VerdictPlannedStepsIncomplete";
    public const string DeclaredStepNotExecuted = "VerdictDeclaredStepNotExecuted";
    public const string EquipmentError = "VerdictEquipmentError";
}

/// <summary>一次测试的判定覆盖度统计，随记录快照冻结。</summary>
public sealed record TestVerdictStatistics(
    int PlannedSteps,
    int CompletedSteps,
    int RequiredJudgementCount,
    int ActualJudgementCount,
    int InvalidMeasurementCount,
    int MissingJudgementCount)
{
    public bool HasStepShortfall => CompletedSteps < PlannedSteps;
    public bool HasInvalidMeasurement => InvalidMeasurementCount > 0;
    public bool HasMissingJudgement => MissingJudgementCount > 0;
}

/// <summary>判定器输入：引擎只提供事实，规则集中在 <see cref="TestVerdictEvaluator"/>。</summary>
public sealed record TestVerdictInput(
    int PlannedSteps,
    int CompletedSteps,
    int RequiredJudgementCount,
    int ActualJudgementCount,
    int InvalidMeasurementCount,
    int MissingJudgementCount,
    bool HasAnyFailure,
    bool DeclaredValuesParticipateInJudgement,
    bool DeclaredMeasurementStepsExecuted,
    bool HasEquipmentError = false);

/// <summary>判定器输出：终态 + 原因码 + 覆盖度统计。</summary>
public sealed record TestVerdictResult(
    TestVerdict Verdict,
    string ReasonCode,
    TestVerdictStatistics Statistics)
{
    public bool IsPassed => Verdict == TestVerdict.Passed;
    public bool IsFailed => Verdict == TestVerdict.Failed;
    public bool IsMeasurementOnly => Verdict == TestVerdict.NotTested;
}

/// <summary>
/// 测试终态裁决（fail-closed）：
/// 任何无法证明“全部计划步骤完成、全部配置判定项产生且有效”的情况，
/// 都不允许得到 <see cref="TestVerdict.Passed"/>。
/// </summary>
public static class TestVerdictEvaluator
{
    public static TestVerdictResult Evaluate(TestVerdictInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var stats = new TestVerdictStatistics(
            PlannedSteps: Math.Max(0, input.PlannedSteps),
            CompletedSteps: Math.Max(0, input.CompletedSteps),
            RequiredJudgementCount: Math.Max(0, input.RequiredJudgementCount),
            ActualJudgementCount: Math.Max(0, input.ActualJudgementCount),
            InvalidMeasurementCount: Math.Max(0, input.InvalidMeasurementCount),
            MissingJudgementCount: Math.Max(0, input.MissingJudgementCount));

        if (input.HasEquipmentError)
            return Result(TestVerdict.EquipmentError, TestVerdictReasonCodes.EquipmentError, stats);

        if (stats.HasStepShortfall)
            return Result(TestVerdict.Incomplete, TestVerdictReasonCodes.PlannedStepsIncomplete, stats);

        if (input.DeclaredValuesParticipateInJudgement && !input.DeclaredMeasurementStepsExecuted)
            return Result(TestVerdict.Incomplete, TestVerdictReasonCodes.DeclaredStepNotExecuted, stats);

        if (stats.HasInvalidMeasurement)
            return Result(TestVerdict.Invalid, TestVerdictReasonCodes.InvalidMeasurement, stats);

        // 所有判定项关闭：仅采集数据，必须显示“仅测量”，绝不能因为 Any() 为空而判 OK。
        if (stats.RequiredJudgementCount == 0)
            return Result(TestVerdict.NotTested, TestVerdictReasonCodes.MeasurementOnly, stats);

        if (stats.HasMissingJudgement)
            return Result(TestVerdict.Incomplete, TestVerdictReasonCodes.MissingJudgement, stats);

        if (input.HasAnyFailure)
            return Result(TestVerdict.Failed, TestVerdictReasonCodes.MeasurementFailed, stats);

        return Result(TestVerdict.Passed, TestVerdictReasonCodes.Passed, stats);
    }

    /// <summary>配置要求判定项数量：仅统计计划执行的步骤；仅测量模式强制为 0。</summary>
    public static int CountRequiredJudgements(VacuumModelSetting model, IEnumerable<string> plannedSteps)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.MeasurementOnlyMode) return 0;
        int count = 0;
        foreach (var step in plannedSteps)
        {
            if (!model.IsStepEnabled(step)) continue;
            count += model.GetStepLimit(step).EffectiveItems.Count;
        }
        return count;
    }

    /// <summary>实际配置要求但未产生的判定项数量。</summary>
    public static int CountMissingJudgements(
        VacuumModelSetting model,
        IEnumerable<string> plannedSteps,
        IReadOnlyList<StepJudgement> judgements)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(judgements);
        if (model.MeasurementOnlyMode) return 0;

        var actual = new HashSet<string>(
            judgements.Select(j => $"{j.Step}\u001f{j.ItemKey}"),
            StringComparer.OrdinalIgnoreCase);
        int missing = 0;
        foreach (var step in plannedSteps)
        {
            if (!model.IsStepEnabled(step)) continue;
            foreach (var item in model.GetStepLimit(step).EffectiveItems)
            {
                if (!actual.Contains($"{step}\u001f{item}")) missing++;
            }
        }
        return missing;
    }

    /// <summary>无效测量项数量：NaN / Infinity 一律不得视为合格。</summary>
    public static int CountInvalidMeasurements(IEnumerable<StepJudgement> judgements)
        => judgements.Count(j => !double.IsFinite(j.Value));

    /// <summary>
    /// 申报值参与判定时的测量步骤前置条件：输入功率依赖全开步骤，
    /// 吸入功率/吸入效率依赖至少一个效率步骤。对应步骤没有执行时不得判合格。
    /// </summary>
    public static bool DeclaredMeasurementStepsExecuted(
        VacuumModelSetting model,
        IReadOnlyCollection<string> executedSteps)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(executedSteps);

        bool needsOpen = model.DeclaredInputPowerW > 0;
        bool needsEfficiency = model.DeclaredSuctionPowerW > 0 || model.DeclaredEfficiencyPct > 0;
        bool hasOpen = executedSteps.Contains(TestSteps.Open, StringComparer.OrdinalIgnoreCase);
        bool hasEfficiency = executedSteps.Any(step => TestSteps.IsEfficiency(step));
        return (!needsOpen || hasOpen) && (!needsEfficiency || hasEfficiency);
    }

    private static TestVerdictResult Result(
        TestVerdict verdict, string reasonCode, TestVerdictStatistics statistics)
        => new(verdict, reasonCode, statistics);
}