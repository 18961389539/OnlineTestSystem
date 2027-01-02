using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

// ApplyVoltageCorrection：是否应用 Vrv/Vm 电压修正。
// IEC/GB/EN 在 7.3.7.5 中按额定电压修正（h∝(Vrv/Vm)^1.33、P1∝(Vrv/Vm)^2）；
// ASTM F558-21 在额定电压 ±1% 下测量，不做电压修正。
public sealed record IecComputeInput(
    double HoleSizeMm,
    double TestVolt,
    double TestCurrent,
    double TestPower,
    double TestH,
    double RatedVoltage,
    double RoomTempC,
    double RoomHumiRh,
    double RoomPressKpa,
    bool ApplyVoltageCorrection = true);

/// <summary>
/// 空气参数计算结果。
/// <para>
/// <see cref="CorrectH"/> 与 <see cref="TestQ_Ls"/>/<see cref="TestP2"/>/<see cref="CorrectPow"/> 保持内部 SI 口径
/// （kPa / L/s / W）。美标 ASTM F558-21 的 <see cref="CorrectH"/> 是修正真空度按
/// <see cref="FlowUnitConverter.KpaToInH2O"/> 折算回的 kPa 值（× 该常数即得标准 inH₂O 读数）。
/// </para>
/// </summary>
public sealed record IecComputeResult(
    double CorrectH,
    double TestQ_Ls,
    double TestQ_M3Min,
    double TestP2,
    double CorrectPow,
    double TestEta,
    double FlowCorrectionFactor = 1.0,
    bool IsAstm = false,
    double AstmCs = 1.0,
    double AstmBtInHg = 0.0);

public static class AirParaCalculator
{
    public const double StainlessSteelPlateThicknessMm = 2.0;

    // ASTM F558-21 9.1~9.3 常数。
    public const double AstmKpaToInHg = 3.3864;
    public const double AstmFlowConstant = 21.844;
    public const double AstmPowerConstant = FlowUnitConverter.AirWattsConstant;
    public const double MmPerInch = 25.4;

    /// <summary>按配方标准选择计算公式：美标走 ASTM F558-21 分支，其余（国标/欧标）走 IEC 分支。</summary>
    public static IecComputeResult Compute(IecComputeInput input, TestStandard standard)
        => standard == TestStandard.US ? ComputeAstm(input) : ComputeIec(input);

    /// <summary>
    /// IEC 60312-1:2010+A1:2011 / IEC 62885-2:2016 / GB/T 38048.2-2021 7.3.7.5、7.3.7.3：
    /// <para>Dm = (Pm + Δp_RH)/101.3 × 293/(tm + 273)，Δp_RH = 0.001×[0.44 − RH×(2.32+0.212tm+0.00028tm³)]；</para>
    /// <para>h = hm × Dm^(-0.67) × (Vrv/Vm)^1.33；</para>
    /// <para>q（B 法孔板）= α × 0.032 × d² × √h，α = 0.595 + 0.0776·s/d − 0.0017·h；</para>
    /// <para>P1 = P1m × Dm^(-0.5) × (Vrv/Vm)^2.00，P2 = h×q，η = P2/P1×100。</para>
    /// 注：标准中 q = qm × Dm^(-0.17) × (Vrv/Vm)^0.67 的额外修正只适用于 A 法（直接测风量），
    /// B 法孔板风量已由修正后的 h 算出，不再乘 Dm/电压因子。
    /// </summary>
    public static IecComputeResult ComputeIec(IecComputeInput input)
    {
        if (input.TestVolt <= 0)
        {
            return new IecComputeResult(0, 0, 0, 0, 0, 0);
        }

        // 仅 IEC/GB/EN 分支做电压修正；ASTM 分支不修正电压（Vrv/Vm 视为 1）。
        double vrvVm = input.ApplyVoltageCorrection ? input.RatedVoltage / input.TestVolt : 1.0;
        double prh = 0.001 * (0.44 - input.RoomHumiRh * (2.32 + 0.212 * input.RoomTempC + 0.00028 * Math.Pow(input.RoomTempC, 3)));
        double dM = ((input.RoomPressKpa + prh) / 101.3) * (293.0 / (273.0 + input.RoomTempC));

        double f = Math.Pow(dM, -0.67);
        double correctH = input.TestH * f * Math.Pow(vrvVm, 1.33);

        // 7.3.7.3 B 法：风量直接由修正后的真空度 h 按孔板公式计算，无额外密度/电压因子。
        double testQ = ComputeFlowLps(input.HoleSizeMm, correctH);

        double testP2 = correctH * testQ;
        // 7.3.7.5 修正输入功率 P1；标准效率 η = P2 / P1（均取修正后数值）。
        double correctPow = input.TestPower * Math.Pow(dM, -0.5) * Math.Pow(vrvVm, 2);
        double testEta = correctPow > 0 ? (testP2 / correctPow) * 100.0 : 0;

        return new IecComputeResult(
            CorrectH: correctH,
            TestQ_Ls: testQ,
            TestQ_M3Min: testQ * 0.06,
            TestP2: testP2,
            CorrectPow: correctPow,
            TestEta: testEta,
            FlowCorrectionFactor: 1.0);
    }

    /// <summary>
    /// ASTM F558-21 9.1~9.3：
    /// <para>Dr（Bt/Td/Tw 公式）→ Cs = 1+0.667(1−Dr)、Cp = 1+0.5(1−Dr)；</para>
    /// <para>hs = Cs·h（inH₂O）→ Q = 21.844·D(in)²·K1·√hs（CFM）→ AP = 0.117354·Q·hs（W）；</para>
    /// <para>修正输入功率 Ps = Cp·P，效率 η = AP/Ps×100。</para>
    /// K1 按 F558-21 表 1 的 r² 有理式与标准孔径取值；输入 TestH 为已乘孔径真空度系数的 kPa。
    /// </summary>
    public static IecComputeResult ComputeAstm(IecComputeInput input)
    {
        double btInHg = input.RoomPressKpa / AstmKpaToInHg;
        double tdC = input.RoomTempC;
        double twC = -5.806 + 0.672 * tdC - 0.006 * tdC * tdC
                    + (0.061 + 0.004 * tdC + 0.000099 * tdC * tdC) * input.RoomHumiRh
                    + (-0.000033 - 0.000005 * tdC - 0.0000001 * tdC * tdC) * Math.Sqrt(Math.Max(0, input.RoomHumiRh));

        double tdF = tdC * 9.0 / 5.0 + 32.0;
        double twF = twC * 9.0 / 5.0 + 32.0;
        double dUp = 17.68 * btInHg - 0.001978 * twF * twF + 0.1064 * twF
                     + 0.0024575 * btInHg * (tdF - twF) - 2.741;
        double dDown = tdF + 459.7;
        double dr = dUp / dDown;
        double cs = 1.0 + 0.667 * (1.0 - dr);
        double cp = 1.0 + 0.5 * (1.0 - dr);

        // 9.1.2 hs = Cs·h；h 为未修正真空度（inH₂O），与全程序统一按 KpaToInH2O 换算。
        double testHInH2O = input.TestH * FlowUnitConverter.KpaToInH2O;
        double correctHInH2O = testHInH2O * cs;

        double k1 = ResolveAstmK1(input.HoleSizeMm, testHInH2O, btInHg);
        double testQ_Ls = ComputeAstmFlowLps(input.HoleSizeMm, correctHInH2O, k1);
        double testP2 = ComputeAstmP2W(testQ_Ls, correctHInH2O);
        double correctPow = input.TestPower * cp;
        double testEta = correctPow > 0 ? testP2 / correctPow * 100.0 : 0;

        return new IecComputeResult(
            // 与显示/判定层同一常数：ApplyVacuum 乘 KpaToInH2O 后即得 hs（inH₂O）。
            CorrectH: input.TestH * cs,
            TestQ_Ls: testQ_Ls,
            TestQ_M3Min: testQ_Ls * 0.06,
            TestP2: testP2,
            CorrectPow: correctPow,
            TestEta: testEta,
            FlowCorrectionFactor: 1.0,
            IsAstm: true,
            AstmCs: cs,
            AstmBtInHg: btInHg);
    }

    /// <summary>美标 ASTM 风量（L/s）：Q(CFM) = 21.844 × 孔径(inch)² × K1 × √CorrectH(inH₂O)。</summary>
    public static double ComputeAstmFlowLps(double holeSizeMm, double correctHInH2O, double k1)
    {
        if (!(holeSizeMm > 0.1) || !double.IsFinite(correctHInH2O) || correctHInH2O <= 0) return 0;
        double holeInch = holeSizeMm / MmPerInch;
        double qCfm = AstmFlowConstant * holeInch * holeInch * k1 * Math.Sqrt(correctHInH2O);
        return qCfm / FlowUnitConverter.LiterPerSecondToCfm;
    }

    /// <summary>美标 ASTM 吸入功率（W）：P2 = 0.117354 × Q(CFM) × CorrectH(inH₂O)。</summary>
    public static double ComputeAstmP2W(double flowLps, double correctHInH2O)
        => AstmPowerConstant * (flowLps * FlowUnitConverter.LiterPerSecondToCfm) * correctHInH2O;

    /// <summary>
    /// ASTM F558-21 表 1 孔板流量系数 K1：
    /// K1 = (A·r² − B)/(r² − C)，r = (0.4912·Bt − 0.03607·h)/(0.4912·Bt)，
    /// 其中 Bt 为试验站气压（inHg），h 为未修正真空度（inH₂O）；按最接近的标准孔径取 A/B/C。
    /// </summary>
    public static double ResolveAstmK1(double holeSizeMm, double testHInH2O, double btInHg)
    {
        if (!(btInHg > 0) || !double.IsFinite(btInHg) || !double.IsFinite(testHInH2O)) return 0;

        double holeInch = holeSizeMm / MmPerInch;
        AstmK1Entry entry = AstmK1Table[0];
        double best = double.MaxValue;
        foreach (AstmK1Entry candidate in AstmK1Table)
        {
            double delta = Math.Abs(candidate.HoleInch - holeInch);
            if (delta < best)
            {
                best = delta;
                entry = candidate;
            }
        }

        double atmosphericInH2O = 0.4912 * btInHg;
        double r = (atmosphericInH2O - 0.03607 * testHInH2O) / atmosphericInH2O;
        double r2 = r * r;
        double denominator = r2 - entry.C;
        return Math.Abs(denominator) < 1e-12 ? 0 : (entry.A * r2 - entry.B) / denominator;
    }

    /// <summary>由已修正真空度 CorrectH（kPa）与孔板直径（mm）计算风量（L/s），不含密度/电压修正因子。</summary>
    public static double ComputeFlowLps(double holeSizeMm, double correctH)
    {
        if (!(holeSizeMm > 0.1) || !double.IsFinite(correctH) || correctH < 0)
            return 0;
        double alfa = 0.595 + 0.0776 * StainlessSteelPlateThicknessMm / holeSizeMm - 0.0017 * correctH;
        return alfa * 0.032 * holeSizeMm * holeSizeMm * Math.Sqrt(correctH);
    }

    /// <summary>
    /// 效率 η = P2 / P1 × 100（P1 为标准修正后的输入功率 CorrectPow）。
    /// ⚠️ 必须传未乘 KP2 的原始 TestP2（KP2 只作用于显示/判定的吸入功率，不改效率分子）。
    /// </summary>
    public static double RecomputeEta(double rawTestP2, double correctedInputPower)
    {
        if (correctedInputPower <= 0) return 0;
        return (rawTestP2 / correctedInputPower) * 100.0;
    }

    /// <summary>老程序自动测试每孔读取次数（frmTest.cs：ReadCount = 5；手动模式在采样入口改为 1）。</summary>
    public const int LegacyReadCount = 5;

    /// <summary>
    /// 真空度聚合：
    /// legacy=true 按老程序 GetAverageTestHandP：读数多于 3 个时去掉一个最大值和一个最小值再求平均
    ///（5 次即取中间 3 个的平均），否则全部平均；legacy=false 保留原“取最大值”口径。
    /// </summary>
    public static double AggregateVacuumH(IReadOnlyList<double> samples, bool legacyDivideMaxBy3)
    {
        if (samples.Count == 0) return 0;
        if (!legacyDivideMaxBy3) return samples.Max();
        return LegacyTrimmedAverage(samples);
    }

    /// <summary>
    /// 老程序 GetAverageTestHandP 的去极值平均：count &gt; 3 时减去一个最大值和一个最小值，
    /// 除以 count - 2；count ≤ 3 时直接求平均（对应旧非自动模式 3 次采样）。
    /// </summary>
    public static double LegacyTrimmedAverage(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0) return 0;
        if (samples.Count <= 3) return samples.Average();
        double sum = 0;
        double max = samples[0];
        double min = samples[0];
        foreach (double value in samples)
        {
            sum += value;
            if (value > max) max = value;
            else if (value < min) min = value;
        }
        return (sum - max - min) / (samples.Count - 2);
    }

    public static double AggregateAverage(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0) return 0;
        var normalized = new double[samples.Count];
        for (int i = 0; i < samples.Count; i++)
        {
            normalized[i] = (i > 0 && samples[i] == 0) ? normalized[i - 1] : samples[i];
        }
        return normalized.Average();
    }

    public static JudgementStatus JudgeRange(double value, double lo, double hi)
        => value >= lo && value <= hi ? JudgementStatus.Ok : JudgementStatus.Ng;

    // 老程序多孔曲线最大值公式的入口别名，便于沿用旧测试/旧工具直接调用。
    public static double CalculateCurveMax(double[] dX, double[] dY, int n, ref double dXm)
        => LegacyCurveCalculator.CalculateCurveMax(dX, dY, n, ref dXm);

    public static double CalculateZeroCrossX(double[] dX, double[] dY, int n)
        => LegacyCurveCalculator.CalculateZeroCrossX(dX, dY, n);

    private readonly record struct AstmK1Entry(
        double HoleInch, double A, double B, double C);

    // ASTM F558-21 表 1 Orifice Flow Coefficient Equations (K1)：
    // K1 = (A·r² − B)/(r² − C)，15 个标准孔径（2.500 in ~ 0.250 in）。
    private static readonly AstmK1Entry[] AstmK1Table =
    {
        new(2.5,   0.5660, 0.59024, 1.0400),
        new(2.25,  0.5709, 0.5878,  1.0279),
        new(2.0,   0.5757, 0.5853,  1.0157),
        new(1.75,  0.5695, 0.5839,  1.0235),
        new(1.5,   0.5719, 0.5820,  1.0165),
        new(1.375, 0.5680, 0.5826,  1.0235),
        new(1.25,  0.5717, 0.5814,  1.0152),
        new(1.125, 0.5675, 0.5819,  1.0225),
        new(1.0,   0.5687, 0.5785,  1.0146),
        new(0.875, 0.5740, 0.5841,  1.0158),
        new(0.75,  0.5715, 0.5807,  1.0138),
        new(0.625, 0.5692, 0.5767,  1.0104),
        new(0.5,   0.5694, 0.5786,  1.0138),
        new(0.375, 0.5553, 0.5754,  1.0263),
        new(0.25,  0.5575, 0.5955,  1.0468)
    };
}
