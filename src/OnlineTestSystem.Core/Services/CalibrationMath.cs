using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 一次测试里"系数生效前"的原始量。用于标定页的试算预览：
/// 有了它，改系数之前就能看到"同一组读数会被改成什么"。
/// </summary>
public sealed record CalibrationRawSample(
    double Flow_Ls,
    double Flow_M3Min,
    double Power,
    double Current,
    double RawP2,
    double RawEta,
    double CorrectH,
    bool UnitIsLiterPerSec,
    FlowUnit? FlowUnit = null);

/// <summary>按某个标定档换算后的结果（与测试记录里落库的口径一致，含各自的小数位）。</summary>
public sealed record CalibrationApplied(
    double Flow,
    double Power,
    double Current,
    double InletPower,
    double Efficiency,
    double Vacuum);

/// <summary>
/// 标定系数的作用点，**测试引擎与试算预览共用这一份**。
/// <para>
/// 为什么必须共用：系数乘在"哪一步、乘谁、保留几位"这些细节上，
/// 一旦界面另写一遍，试算结果就会和实际判定慢慢漂移——而质检员正是<em>照着预览</em>改系数的，
/// 漂移比没有预览更危险。
/// </para>
/// <para>
/// 每个方法都刻意保留引擎原来的 <see cref="Math.Round(double, int)"/> 位置：
/// 先对原始量取整再乘系数（不是乘完再取整），这是 VB6 口径，改顺序会变数。
/// </para>
/// <para>
/// 当前<b>不参与</b>换算的两个系数，写在这里以免后人以为漏了：
/// <c>KShutH</c> 只在全闭步骤作为采集压力乘子使用（不进判定值本身）；
/// <c>KRpm</c> 目前没有任何计算引用（数据库与界面有，引擎不用）。
/// </para>
/// </summary>
public static class CalibrationMath
{
    /// <summary>全开风量：原始风量按配置单位取三位后再乘系数。</summary>
    public static double ApplyFlow(CalibrationProfile profile, double flowLs, double flowM3Min, bool unitIsLiterPerSec)
        => ApplyFlow(profile, flowLs, flowM3Min,
            unitIsLiterPerSec ? FlowUnit.LiterPerSecond : FlowUnit.CubicMeterPerMinute);

    /// <summary>全开风量（支持 L/s、m³/min、CFM）：先换算到配方单位取三位，再乘 KOpenQ。</summary>
    public static double ApplyFlow(CalibrationProfile profile, double flowLs, double flowM3Min, FlowUnit unit)
    {
        double raw = unit switch
        {
            FlowUnit.CubicMeterPerMinute => flowM3Min,
            FlowUnit.Cfm => FlowUnitConverter.FromLitersPerSecond(flowLs, FlowUnit.Cfm),
            _ => flowLs
        };
        return profile.KOpenQ * Math.Round(raw, 3);
    }

    /// <summary>全开功率：原始功率取三位后乘系数。</summary>
    public static double ApplyPower(CalibrationProfile profile, double power)
        => profile.KOpenPow * Math.Round(power, 3);

    /// <summary>全开电流：原始电流取两位后乘系数。</summary>
    public static double ApplyCurrent(CalibrationProfile profile, double current)
        => profile.KOpenCur * Math.Round(current, 2);

    /// <summary>吸入功率：原始 P2 乘系数后取三位。</summary>
    public static double ApplyInletPower(CalibrationProfile profile, double rawP2)
        => Math.Round(profile.KP2 * rawP2, 3);

    /// <summary>效率：原始效率（未乘系数）乘系数后取三位。</summary>
    public static double ApplyEfficiency(CalibrationProfile profile, double rawEta)
        => Math.Round(profile.KEta * rawEta, 3);

    /// <summary>真空度：系数不参与（KShutH 已在采集阶段生效），只做两位取整。</summary>
    public static double ApplyVacuum(double correctH) => Math.Round(correctH, 2);

    /// <summary>真空度（按标准/配方单位）：内部 kPa 换算到 kPa 或 inH₂O 后取两位。</summary>
    public static double ApplyVacuum(double correctHkpa, PressureUnit unit)
        => Math.Round(FlowUnitConverter.VacuumFromKpa(correctHkpa, unit), 2);

    /// <summary>把一个完整样本按某个标定档换算一遍，供试算预览使用。</summary>
    public static CalibrationApplied Apply(CalibrationProfile profile, CalibrationRawSample sample)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(sample);

        var unit = sample.FlowUnit
                   ?? (sample.UnitIsLiterPerSec ? FlowUnit.LiterPerSecond : FlowUnit.CubicMeterPerMinute);
        return new CalibrationApplied(
            Flow: ApplyFlow(profile, sample.Flow_Ls, sample.Flow_M3Min, unit),
            Power: ApplyPower(profile, sample.Power),
            Current: ApplyCurrent(profile, sample.Current),
            InletPower: ApplyInletPower(profile, sample.RawP2),
            Efficiency: ApplyEfficiency(profile, sample.RawEta),
            Vacuum: ApplyVacuum(sample.CorrectH));
    }
}
