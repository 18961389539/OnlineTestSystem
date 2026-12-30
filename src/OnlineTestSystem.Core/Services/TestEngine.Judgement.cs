using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Judgement 部分（partial 拆分，主文件为 TestEngine.cs）。
/// </summary>
public sealed partial class TestEngine
{
    /// <summary>
    /// 切换继电器并校验应答。
    /// VB6 把 OperateOnOff 的返回值全部丢弃（frmMain.frm:2378/2383/2396/2406/2417 等），
    /// 板卡掉线或应答不符时气缸不动作，但流程照常走完，会基于错误气路算出 TestQ/TestP2/TestVacuum
    /// 并写库、判 OK/NG —— 属于静默错数据。驱动层已能返回 false，这里必须接住。
    /// </summary>
    /// <summary>判定一项并记入明细；返回状态供界面行直接复用，避免二次计算。</summary>
    internal static JudgementStatus Judge(
        List<StepJudgement> list, string step, string itemKey, double value, double lo, double hi)
    {
        var status = AirParaCalculator.JudgeRange(value, lo, hi);
        list.Add(new StepJudgement(step, itemKey, value, lo, hi, status));
        return status;
    }

    /// <summary>
    /// 按配方开关决定是否判定。关掉的指标照常测量、照常落库与进报告，
    /// 只是不参与 OK/NG 汇总，所以这里返回 NotTested 而不是 Ok。
    /// </summary>
    internal static JudgementStatus JudgeIf(
        List<StepJudgement> list, ModelStepLimit limits, string itemKey, double value, double lo, double hi)
        => limits.IsJudged(itemKey)
            ? Judge(list, limits.Step, itemKey, value, lo, hi)
            : JudgementStatus.NotTested;

    internal static JudgementStatus FlagIf(ModelStepLimit limits, string itemKey, double value, double lo, double hi)
        => limits.IsJudged(itemKey)
            ? AirParaCalculator.JudgeRange(value, lo, hi)
            : JudgementStatus.NotTested;

    /// <summary>
    /// 效率步骤判六项：吸入功率、吸入效率，以及本步实测的功率/电流/风量/真空度。
    /// 后四项在 v2 之前只记录不判定，导致「效率 2 阶段电流超差」这类问题被静默放过。
    /// v3 起每项还受配方开关控制（<see cref="ModelStepLimit.IsJudged"/>）。
    /// </summary>
    private static void JudgeEfficiencyStep(
        List<StepJudgement> list, ModelStepLimit limits,
        double p2, double eta, double power, double current, double flow, double vacuum)
    {
        JudgeIf(list, limits, JudgeItemKeys.InletPower, p2, limits.P2Lo, limits.P2Hi);
        JudgeIf(list, limits, JudgeItemKeys.InletEfficiency, eta, limits.EfficLo, limits.EfficHi);
        JudgeIf(list, limits, JudgeItemKeys.Power, power, limits.PowerLo, limits.PowerHi);
        JudgeIf(list, limits, JudgeItemKeys.Current, current, limits.CurLo, limits.CurHi);
        JudgeIf(list, limits, JudgeItemKeys.Flow, flow, limits.QLo, limits.QHi);
        JudgeIf(list, limits, JudgeItemKeys.Vacuum, vacuum, limits.VacLo, limits.VacHi);
    }
}
