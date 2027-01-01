using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

// ApplyVoltageCorrection：是否应用 VrvVm 电压修正。旧版 AirPerformanceTestSystem 的 ASTM 分支不修正电压，
// IEC 分支（H∝VrvVm^1.33、Q∝VrvVm^0.67、修正功率∝VrvVm^2）才使用。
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
/// <see cref="CorrectH"/> 与 <see cref="TestQ_Ls"/>/<see cref="TestP2"/> 保持内部 SI 口径（kPa / L/s / W）；
/// 美标 ASTM 为还原老程序（以 inH₂O/CFM 计算）的落库值，<see cref="CorrectH"/> 采用
/// “× <see cref="FlowUnitConverter.KpaToInH2O"/> 后等于老程序 CorrectH(inH₂O)”的 kPa 等价值。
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

    // 以下常量来自老程序 AirParaCompute.CorrectH_ASTM / ComputeQ_ASTM / ComputeP2_ASTM。
    public const double AstmKpaToInHg = 3.3864;
    public const double AstmKpaToInH2O = 4.018622;
    public const double AstmFlowConstant = 21.844;
    public const double AstmPowerConstant = 0.117354;
    public const double MmPerInch = 25.4;

    /// <summary>按配方标准选择计算公式：美标走老程序 ASTM 分支，其余走 IEC 分支。</summary>
    public static IecComputeResult Compute(IecComputeInput input, TestStandard standard)
        => standard == TestStandard.US ? ComputeAstm(input) : ComputeIec(input);

    /// <summary>
    /// 1:1 复刻 VB6 modAirParaCompute.bas 中的 ComputeIEC 全部计算逻辑
    /// （包含老程序 ComputeQ_IEC 中的 Dm^0.17 × VrvVm^0.67 因子）。
    /// </summary>
    public static IecComputeResult ComputeIec(IecComputeInput input)
    {
        if (input.TestVolt <= 0)
        {
            return new IecComputeResult(0, 0, 0, 0, 0, 0);
        }

        // 旧版口径：仅 IEC 分支做电压修正；美标 ASTM 分支不修正电压（VrvVm 视为 1）。
        double vrvVm = input.ApplyVoltageCorrection ? input.RatedVoltage / input.TestVolt : 1.0;
        double prh = 0.001 * (0.44 - input.RoomHumiRh * (2.32 + 0.212 * input.RoomTempC + 0.00028 * Math.Pow(input.RoomTempC, 3)));
        double dM = ((input.RoomPressKpa + prh) / 101.3) * (293.0 / (273.0 + input.RoomTempC));

        double f = Math.Pow(dM, -0.67);
        double correctH = input.TestH * f * Math.Pow(vrvVm, 1.33);
        // 老程序 ComputeQ_IEC 在 CorrectH 之外再乘的密度/电压因子（AirParaCompute.cs:148）。
        double flowCorrectionFactor = Math.Pow(dM, 0.17) * Math.Pow(vrvVm, 0.67);

        double testQ = ComputeFlowLps(input.HoleSizeMm, correctH) * flowCorrectionFactor;

        double testP2 = correctH * testQ;
        double correctPow = input.TestPower * Math.Pow(dM, -0.5) * Math.Pow(vrvVm, 2);
        double testEta = input.TestPower > 0 ? (testP2 / input.TestPower) * 100.0 : 0;

        return new IecComputeResult(
            CorrectH: correctH,
            TestQ_Ls: testQ,
            TestQ_M3Min: testQ * 0.06,
            TestP2: testP2,
            CorrectPow: correctPow,
            TestEta: testEta,
            FlowCorrectionFactor: flowCorrectionFactor);
    }

    /// <summary>
    /// 1:1 复刻老程序 AirParaCompute.ComputeASTM 分支：
    /// CorrectH_ASTM（Tw/Dr/Cs、×4.018622 转 inH₂O）→ ComputeQ_ASTM（按孔位 K1）→ ComputeP2_ASTM → ComputeEta → CorrectP1_ASTM(Cp)。
    /// 输入 TestH 为已乘孔径真空度系数的 kPa；HoleSizeMm 为 mm（内部换算英寸参与 ASTM 公式）。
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

        // 老程序：TestH = HoleHK * TestH * 4.018622（inH₂O）；CorrectH = TestH * Cs。
        double testHInH2O = input.TestH * AstmKpaToInH2O;
        double correctHInH2O = testHInH2O * cs;

        double k1 = ResolveAstmK1(input.HoleSizeMm, testHInH2O, btInHg);
        double testQ_Ls = ComputeAstmFlowLps(input.HoleSizeMm, correctHInH2O, k1);
        double testP2 = ComputeAstmP2W(testQ_Ls, correctHInH2O);
        double testEta = input.TestPower > 0 ? testP2 / input.TestPower * 100.0 : 0;
        double correctPow = input.TestPower * cp;

        return new IecComputeResult(
            // ApplyVacuum 会把内部 kPa 按 KpaToInH2O(4.01463) 转回 inH₂O；
            // 这里按 4.01463 反算，保证落库的真空度就是老程序 CorrectH 的 inH₂O 值。
            CorrectH: correctHInH2O / FlowUnitConverter.KpaToInH2O,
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

    /// <summary>老程序 ComputeQ_ASTM 的 K1（按孔位/最近标准孔径取系数）。</summary>
    public static double ResolveAstmK1(double holeSizeMm, double testHInH2O, double btInHg)
    {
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

        double numerator = entry.AH * testHInH2O + entry.AB * btInHg;
        double denominator = entry.BH * testHInH2O + entry.BB * btInHg;
        return denominator == 0 ? 0 : numerator / denominator;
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
    /// 重算效率（对应 VB6 ComputeETA2/22/3 中第二次调用的 ComputeEta）。
    /// ⚠️ 必须传未乘 KP2 的原始 TestP2：VB6 的 ComputeEta 读的是 g_AirPara.TestP2，
    /// 而 KP2 只写进显示副本 m_EtaTestVal.P2，从未写回 g_AirPara.TestP2。
    /// </summary>
    public static double RecomputeEta(double rawTestP2, double testPower)
    {
        if (testPower <= 0) return 0;
        return (rawTestP2 / testPower) * 100.0;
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
        double HoleInch, double AH, double AB, double BH, double BB);

    // 老程序 AirParaCompute.ComputeQ_ASTM 的 15 个标准孔位 K1 系数（H=TestH inH₂O, B=Bt inHg）。
    private static readonly AstmK1Entry[] AstmK1Table =
    {
        new(2.5,   0.020416, 0.011907, 0.03607, 0.019648),
        new(2.25,  0.020592, 0.008301, 0.03607, 0.013704),
        new(2.0,   0.020765, 0.004715, 0.03607, 0.0077118),
        new(1.75,  0.020542, 0.007073, 0.03607, 0.011543),
        new(1.5,   0.020628, 0.004961, 0.03607, 0.008104),
        new(1.375, 0.020488, 0.007172, 0.03607, 0.011543),
        new(1.25,  0.020621, 0.004764, 0.03607, 0.007466),
        new(1.125, 0.02047,  0.007073, 0.03607, 0.011052),
        new(1.0,   0.020513, 0.004813, 0.03607, 0.00717152),
        new(0.875, 0.020704, 0.004961, 0.03607, 0.0077609),
        new(0.75,  0.020614, 0.004519, 0.03607, 0.006778),
        new(0.625, 0.020531, 0.003684, 0.03607, 0.005108),
        new(0.5,   0.0205382, 0.004519, 0.03607, 0.00678),
        new(0.375, 0.020029, 0.009873, 0.03607, 0.012918),
        new(0.25,  0.020109, 0.018665, 0.03607, 0.022988)
    };
}
