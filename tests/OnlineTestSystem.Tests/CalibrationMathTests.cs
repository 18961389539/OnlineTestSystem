using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 标定系数换算的等价性契约。
/// <para>
/// 取整时机按老程序：计算全程不取整（乘完/换算完），只在最终落库/显示时按列小数位取整
///（风量/电流/P2/效率/真空度 2 位，功率 1 位）。
/// </para>
/// </summary>
public class CalibrationMathTests
{
    private static CalibrationProfile Profile(
        double kOpenQ = 1, double kOpenPow = 1, double kOpenCur = 1,
        double kP2 = 1, double kEta = 1, double kShutH = 1, double kRpm = 1) => new()
    {
        ProfileKey = "Amend3a",
        StandardVoltage = 220,
        KOpenQ = kOpenQ,
        KOpenPow = kOpenPow,
        KOpenCur = kOpenCur,
        KP2 = kP2,
        KEta = kEta,
        KShutH = kShutH,
        KRpm = kRpm
    };

    [Fact]
    public void ApplyFlow_MatchesLegacyExpression()
    {
        var profile = Profile(kOpenQ: 1.08);
        double qLs = 12.34567;
        double qM3 = 0.7407402;

        // 中间不取整：系数直接乘原始风量
        Assert.Equal(profile.KOpenQ * qLs,
            CalibrationMath.ApplyFlow(profile, qLs, qM3, unitIsLiterPerSec: true));

        // 单位开关决定用哪个原始量
        Assert.Equal(profile.KOpenQ * qM3,
            CalibrationMath.ApplyFlow(profile, qLs, qM3, unitIsLiterPerSec: false));
    }

    [Fact]
    public void ApplyFlow_DoesNotRoundBeforeMultiplying()
    {
        // 老程序只在落库/显示时取整：先乘再在最终结果处取整，不得先 round 原始量。
        var profile = Profile(kOpenQ: 1.5);
        double raw = 1.23456;

        double applied = CalibrationMath.ApplyFlow(profile, raw, raw * 0.06, unitIsLiterPerSec: true);

        Assert.Equal(1.5 * raw, applied, 12);
        Assert.NotEqual(1.5 * Math.Round(raw, 3), applied);
        Assert.Equal(1.85, CalibrationMath.RoundFlow(applied), 10);
    }

    [Fact]
    public void ApplyPower_And_Current_DoNotRoundBeforeMultiplying()
    {
        var profile = Profile(kOpenPow: 2.0, kOpenCur: 0.5);
        double rawPower = 123.4567;
        double rawCurrent = 1.2345;

        Assert.Equal(2.0 * rawPower, CalibrationMath.ApplyPower(profile, rawPower), 12);
        Assert.Equal(0.5 * rawCurrent, CalibrationMath.ApplyCurrent(profile, rawCurrent), 12);

        // 最终落库小数位：功率 1 位、电流 2 位
        Assert.Equal(246.9, CalibrationMath.RoundPower(2.0 * rawPower), 10);
        Assert.Equal(0.62, CalibrationMath.RoundCurrent(0.5 * rawCurrent), 10);
    }

    [Fact]
    public void ApplyInletPower_MultipliesWithoutIntermediateRounding()
    {
        var profile = Profile(kP2: 1.05);
        Assert.Equal(1.05 * 345.6789, CalibrationMath.ApplyInletPower(profile, 345.6789), 12);
        Assert.Equal(362.96, CalibrationMath.RoundInletPower(1.05 * 345.6789), 10);
    }

    [Fact]
    public void ApplyEfficiency_UsesRawEta_NotYetScaled()
    {
        var profile = Profile(kEta: 1.12);
        double rawEta = 42.12345;
        Assert.Equal(1.12 * rawEta, CalibrationMath.ApplyEfficiency(profile, rawEta), 12);
        Assert.Equal(47.18, CalibrationMath.RoundEfficiency(1.12 * rawEta), 10);
    }

    [Fact]
    public void ApplyVacuum_IgnoresCoefficients_AndDoesNotRound()
    {
        // 真空度不乘任何系数：孔径系数在采集阶段已作用；取整只在最终落库时做。
        Assert.Equal(88.888, CalibrationMath.ApplyVacuum(88.888), 12);
        Assert.Equal(88.89, CalibrationMath.RoundVacuum(88.888), 10);
    }

    [Fact]
    public void Apply_ComposesAllSixValues_WithLegacyFinalRounding()
    {
        var profile = Profile(kOpenQ: 1.1, kOpenPow: 1.2, kOpenCur: 0.9, kP2: 1.05, kEta: 1.02);
        var sample = new CalibrationRawSample(
            Flow_Ls: 13.579,
            Flow_M3Min: 0.81474,
            Power: 456.7891,
            Current: 2.3456,
            RawP2: 98.7654,
            RawEta: 21.6042,
            CorrectH: 12.3456,
            FlowUnit: FlowUnit.LiterPerSecond);

        var applied = CalibrationMath.Apply(profile, sample);

        Assert.Equal(CalibrationMath.RoundFlow(
            CalibrationMath.ApplyFlow(profile, sample.Flow_Ls, sample.Flow_M3Min, FlowUnit.LiterPerSecond)), applied.Flow);
        Assert.Equal(CalibrationMath.RoundPower(
            CalibrationMath.ApplyPower(profile, sample.Power)), applied.Power);
        Assert.Equal(CalibrationMath.RoundCurrent(
            CalibrationMath.ApplyCurrent(profile, sample.Current)), applied.Current);
        Assert.Equal(CalibrationMath.RoundInletPower(
            CalibrationMath.ApplyInletPower(profile, sample.RawP2)), applied.InletPower);
        Assert.Equal(CalibrationMath.RoundEfficiency(
            CalibrationMath.ApplyEfficiency(profile, sample.RawEta)), applied.Efficiency);
        Assert.Equal(CalibrationMath.RoundVacuum(
            CalibrationMath.ApplyVacuum(sample.CorrectH)), applied.Vacuum);
    }

    [Fact]
    public void DefaultProfile_IsIdentity_ExceptFinalColumnRounding()
    {
        // 全是 1.0 的档位只应在落库/显示时按列小数位取整，不改变数量级：这也是"默认不修正"的语义。
        var profile = Profile();
        var sample = new CalibrationRawSample(10.1234, 0.607404, 100.4567, 1.2345, 50.4567, 20.5678, 30.5678, FlowUnit.LiterPerSecond);

        var applied = CalibrationMath.Apply(profile, sample);

        Assert.Equal(10.12, applied.Flow, 10);
        Assert.Equal(100.5, applied.Power, 10);
        Assert.Equal(1.23, applied.Current, 10);
        Assert.Equal(50.46, applied.InletPower, 10);
        Assert.Equal(20.57, applied.Efficiency, 10);
        Assert.Equal(30.57, applied.Vacuum, 10);
    }
}
