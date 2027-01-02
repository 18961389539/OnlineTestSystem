using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 一次测试里"系数生效前"的原始量。用于标定页的试算预览：
/// 有了它，改系数之前就能看到"同一组读数会被改成什么"。
/// <para><c>Power</c> 与 <c>RawEta</c> 按标准修正口径：Power 是修正后输入功率 P1（未乘标定系数），
/// RawEta = RawP2 / Power × 100。</para>
/// </summary>
public sealed record CalibrationRawSample(
    double Flow_Ls,
    double Flow_M3Min,
    double Power,
    double Current,
    double RawP2,
    double RawEta,
    double CorrectH,
    FlowUnit FlowUnit = FlowUnit.LiterPerSecond,
    double? HoleSizeMm = null,
    double FlowCorrectionFactor = 1.0,
    bool IsAstm = false,
    double AstmCs = 1.0,
    double AstmBtInHg = 0.0,
    // 样本来源信息（可选，旧记录/测试可不传）：试算预览据此标注出处并与当前所选箱型比对。
    DateTime? RecordedAt = null,
    string? ModelName = null,
    string? SerialNumber = null,
    // 采集时的孔板厚度（mm）：试算预览按同一厚度重算风量，旧样本缺省按 2.0 mm。
    double OrificePlateThicknessMm = AirParaCalculator.DefaultOrificePlateThicknessMm);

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
/// 取整时机按老程序 <c>AirParaCompute</c>/<c>frmTest.InsertDetail</c>：计算全程不取整，
/// 只在最终落库/显示（<see cref="Apply"/> 的返回值）按老数据库列的小数位取整：
/// 风量 2 位、功率 1 位、电流 2 位、吸入功率 2 位、效率 2 位、真空度 2 位。
/// </para>
/// <para>
/// 真空度/孔径系数不在这里再乘一次：它们在采样阶段按当前步骤孔板直径
/// （<see cref="CalibrationHoleFactors.Resolve"/>，全闭未配置时回退 <c>KShutH</c>）
/// 已乘进压力，再乘会重复修正。试算预览的样本带有孔径时，见
/// <see cref="Apply(CalibrationProfile, CalibrationRawSample)"/> 会按孔径系数重算。
/// </para>
/// <para>
/// <c>KRpm</c> 只作用于转速记录（转速由老程序 SDD4040 后台采集），不参与风量/功率/效率换算。
/// </para>
/// </summary>
public static class CalibrationMath
{
    // 老程序数据库列/显示的小数位：TestQ/TestP2/TestEta/CorrectH=2，TestPower=1，TestCurrent=2。
    public static double RoundFlow(double value) => Math.Round(value, 2);
    public static double RoundPower(double value) => Math.Round(value, 1);
    public static double RoundCurrent(double value) => Math.Round(value, 2);
    public static double RoundInletPower(double value) => Math.Round(value, 2);
    public static double RoundEfficiency(double value) => Math.Round(value, 2);
    public static double RoundVacuum(double value) => Math.Round(value, 2);

    /// <summary>全开风量：原始风量按配置单位换算后直接乘系数（中间不取整）。</summary>
    public static double ApplyFlow(CalibrationProfile profile, double flowLs, double flowM3Min, bool unitIsLiterPerSec)
        => ApplyFlow(profile, flowLs, flowM3Min,
            unitIsLiterPerSec ? FlowUnit.LiterPerSecond : FlowUnit.CubicMeterPerMinute);

    /// <summary>全开风量（支持 L/s、m³/min、CFM）：换算到配方单位后乘 KOpenQ，不提前取整。</summary>
    public static double ApplyFlow(CalibrationProfile profile, double flowLs, double flowM3Min, FlowUnit unit)
    {
        double raw = unit switch
        {
            FlowUnit.CubicMeterPerMinute => flowM3Min,
            FlowUnit.Cfm => FlowUnitConverter.FromLitersPerSecond(flowLs, FlowUnit.Cfm),
            _ => flowLs
        };
        return profile.KOpenQ * raw;
    }

    /// <summary>全开功率：功率直接乘系数，不提前取整。</summary>
    public static double ApplyPower(CalibrationProfile profile, double power)
        => profile.KOpenPow * power;

    /// <summary>全开电流：电流直接乘系数，不提前取整。</summary>
    public static double ApplyCurrent(CalibrationProfile profile, double current)
        => profile.KOpenCur * current;

    /// <summary>吸入功率：原始 P2 乘系数，不提前取整。</summary>
    public static double ApplyInletPower(CalibrationProfile profile, double rawP2)
        => profile.KP2 * rawP2;

    /// <summary>效率：原始效率（未乘系数）乘系数，不提前取整。</summary>
    public static double ApplyEfficiency(CalibrationProfile profile, double rawEta)
        => profile.KEta * rawEta;

    /// <summary>真空度：系数不参与（孔径系数已在采集阶段生效），不在这里取整。</summary>
    public static double ApplyVacuum(double correctH) => correctH;

    /// <summary>真空度（按标准/配方单位）：内部 kPa 换算到 kPa 或 inH₂O，不在这里取整。</summary>
    public static double ApplyVacuum(double correctHkpa, PressureUnit unit)
        => FlowUnitConverter.VacuumFromKpa(correctHkpa, unit);

    /// <summary>
    /// 取某孔板直径在当前标定档下的真空度系数（采样阶段用）。
    /// </summary>
    public static double ResolveHoleFactor(CalibrationProfile profile, double holeSizeMm)
        => CalibrationHoleFactors.Resolve(profile, holeSizeMm);

    /// <summary>
    /// 把一个完整样本按某个标定档换算一遍，供试算预览使用。
    /// 样本带 <see cref="CalibrationRawSample.HoleSizeMm"/> 时，<see cref="CalibrationRawSample.CorrectH"/>
    /// 等字段是未乘孔径系数的原始值，这里按目标标定档的孔径系数重算风量/吸入功率/效率/真空度；
    /// 不带孔径的旧样本保持原换算方式（孔径系数按 1.0）。
    /// </summary>
    public static CalibrationApplied Apply(CalibrationProfile profile, CalibrationRawSample sample)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(sample);

        double flowLs = sample.Flow_Ls;
        double flowM3Min = sample.Flow_M3Min;
        double rawP2 = sample.RawP2;
        double rawEta = sample.RawEta;
        double vacuumH = sample.CorrectH;

        if (sample.HoleSizeMm is double holeSizeMm)
        {
            double holeFactor = CalibrationHoleFactors.Resolve(profile, holeSizeMm);
            vacuumH = sample.CorrectH * holeFactor;
            if (holeSizeMm > 0.1)
            {
                if (sample.IsAstm)
                {
                    double correctHInH2O = vacuumH * FlowUnitConverter.KpaToInH2O;
                    double cs = sample.AstmCs > 0 ? sample.AstmCs : 1.0;
                    // TestH(inH2O) = CorrectH(inH2O) / Cs，K1 需要未乘 Cs 的 TestH 与大气压 Bt。
                    double testHInH2O = correctHInH2O / cs;
                    double k1 = AirParaCalculator.ResolveAstmK1(holeSizeMm, testHInH2O, sample.AstmBtInHg);
                    flowLs = AirParaCalculator.ComputeAstmFlowLps(holeSizeMm, correctHInH2O, k1);
                    rawP2 = AirParaCalculator.ComputeAstmP2W(flowLs, correctHInH2O);
                }
                else
                {
                    flowLs = AirParaCalculator.ComputeFlowLps(
                        holeSizeMm, vacuumH, sample.OrificePlateThicknessMm) * sample.FlowCorrectionFactor;
                    rawP2 = vacuumH * flowLs;
                }
                flowM3Min = flowLs * 0.06;
                rawEta = sample.Power > 0 ? rawP2 / sample.Power * 100.0 : 0;
            }
            else
            {
                // 全闭（无孔板）风量恒为 0。
                flowLs = 0;
                flowM3Min = 0;
                rawP2 = 0;
                rawEta = 0;
            }
        }

        // 与老程序落库口径一致：仅在最终结果处按列小数位取整（预览因此与记录值一致）。
        return new CalibrationApplied(
            Flow: RoundFlow(ApplyFlow(profile, flowLs, flowM3Min, sample.FlowUnit)),
            Power: RoundPower(ApplyPower(profile, sample.Power)),
            Current: RoundCurrent(ApplyCurrent(profile, sample.Current)),
            InletPower: RoundInletPower(ApplyInletPower(profile, rawP2)),
            Efficiency: RoundEfficiency(ApplyEfficiency(profile, rawEta)),
            Vacuum: RoundVacuum(ApplyVacuum(vacuumH)));
    }
}
