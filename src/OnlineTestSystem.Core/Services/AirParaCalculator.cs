using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

public sealed record IecComputeInput(
    double HoleSizeMm,
    double TestVolt,
    double TestCurrent,
    double TestPower,
    double TestH,
    double RatedVoltage,
    double RoomTempC,
    double RoomHumiRh,
    double RoomPressKpa);

public sealed record IecComputeResult(
    double CorrectH,
    double TestQ_Ls,
    double TestQ_M3Min,
    double TestP2,
    double CorrectPow,
    double TestEta);

public static class AirParaCalculator
{
    public const double StainlessSteelPlateThicknessMm = 2.0;

    /// <summary>
    /// 1:1 复刻 VB6 modAirParaCompute.bas 中的 ComputeIEC 全部计算逻辑。
    /// </summary>
    public static IecComputeResult ComputeIec(IecComputeInput input)
    {
        if (input.TestVolt <= 0)
        {
            return new IecComputeResult(0, 0, 0, 0, 0, 0);
        }

        double vrvVm = input.RatedVoltage / input.TestVolt;
        double prh = 0.001 * (0.44 - input.RoomHumiRh * (2.32 + 0.212 * input.RoomTempC + 0.00028 * Math.Pow(input.RoomTempC, 3)));
        double dM = ((input.RoomPressKpa + prh) / 101.3) * (293.0 / (273.0 + input.RoomTempC));

        double f = Math.Pow(dM, -0.67);
        double correctH = input.TestH * f * Math.Pow(vrvVm, 1.33);

        double testQ = 0;
        if (input.HoleSizeMm > 0.1 && correctH >= 0)
        {
            double alfa = 0.595 + 0.0776 * StainlessSteelPlateThicknessMm / input.HoleSizeMm - 0.0017 * correctH;
            testQ = alfa * 0.032 * input.HoleSizeMm * input.HoleSizeMm * Math.Sqrt(correctH);
        }

        double testP2 = correctH * testQ;
        double correctPow = input.TestPower * Math.Pow(dM, -0.5) * Math.Pow(vrvVm, 2);
        double testEta = input.TestPower > 0 ? (testP2 / input.TestPower) * 100.0 : 0;

        return new IecComputeResult(
            CorrectH: correctH,
            TestQ_Ls: testQ,
            TestQ_M3Min: testQ * 0.06,
            TestP2: testP2,
            CorrectPow: correctPow,
            TestEta: testEta);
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

    /// <summary>
    /// 按电压选择标定档（&gt;150V → Amend3a，≤150V → Amend3b）。
    /// 规则统一收口到 <see cref="CalibrationProfileResolver"/>：无效电压不再静默回退到 Amend3a。
    /// </summary>
    public static CalibrationProfile SelectCalibrationProfile(
        double testVolt,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b)
        => CalibrationProfileResolver.SelectByVoltage(testVolt, amend3a, amend3b);

    public static double AggregateVacuumH(IReadOnlyList<double> samples, bool legacyDivideMaxBy3)
    {
        if (samples.Count == 0) return 0;
        double max = samples.Max();
        return legacyDivideMaxBy3 ? max / 3.0 : max;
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
}
