using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 标定系数换算的等价性契约。
/// <para>
/// 这些断言是拿<b>改造前的原始表达式</b>逐条对拍写下来的。引擎与标定页试算共用
/// <see cref="CalibrationMath"/> 之后，任何一处改动（乘错项、少乘、取整顺序变了）
/// 都必须让这里失败——否则界面上的预览会安静地和实际判定分家。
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

        // 改造前：KOpenQ * Math.Round(rawQ, 3)
        Assert.Equal(profile.KOpenQ * Math.Round(qLs, 3),
            CalibrationMath.ApplyFlow(profile, qLs, qM3, unitIsLiterPerSec: true));

        // 单位开关决定用哪个原始量
        Assert.Equal(profile.KOpenQ * Math.Round(qM3, 3),
            CalibrationMath.ApplyFlow(profile, qLs, qM3, unitIsLiterPerSec: false));
    }

    [Fact]
    public void ApplyFlow_RoundsRawValueBeforeMultiplying_NotAfter()
    {
        // 取整顺序是 VB6 口径的一部分：先取整再乘 ≠ 乘完再取整。
        // 这条用例专门钉死顺序，防止有人"顺手优化"成 round(product)。
        var profile = Profile(kOpenQ: 1.5);
        double raw = 1.23456;

        double applied = CalibrationMath.ApplyFlow(profile, raw, raw * 0.06, unitIsLiterPerSec: true);

        Assert.Equal(1.5 * 1.235, applied, 10);
        Assert.NotEqual(Math.Round(1.5 * raw, 3), applied);
    }

    [Fact]
    public void ApplyPower_And_Current_KeepTheirOwnDecimalPlaces()
    {
        var profile = Profile(kOpenPow: 2.0, kOpenCur: 0.5);

        // 功率取三位、电流取两位——两者位数不同是历史口径，不能统一
        Assert.Equal(2.0 * Math.Round(123.4567, 3), CalibrationMath.ApplyPower(profile, 123.4567));
        Assert.Equal(0.5 * Math.Round(1.2345, 2), CalibrationMath.ApplyCurrent(profile, 1.2345));
    }

    [Fact]
    public void ApplyInletPower_MultipliesThenRounds()
    {
        var profile = Profile(kP2: 1.05);
        // 改造前：Math.Round(KP2 * TestP2, 3)
        Assert.Equal(Math.Round(1.05 * 345.6789, 3), CalibrationMath.ApplyInletPower(profile, 345.6789));
    }

    [Fact]
    public void ApplyEfficiency_UsesRawEta_NotYetScaled()
    {
        var profile = Profile(kEta: 1.12);
        double rawEta = 42.12345;
        Assert.Equal(Math.Round(1.12 * rawEta, 3), CalibrationMath.ApplyEfficiency(profile, rawEta));
    }

    [Fact]
    public void ApplyVacuum_IgnoresCoefficients()
    {
        // 真空度不乘任何系数：KShutH 在采集阶段已经作用过，再乘一次就重复修正。
        Assert.Equal(Math.Round(88.888, 2), CalibrationMath.ApplyVacuum(88.888));
        Assert.Equal(Math.Round(88.888, 2), CalibrationMath.ApplyVacuum(88.888));
    }

    [Fact]
    public void Apply_ComposesAllSixValuesConsistently()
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

        Assert.Equal(CalibrationMath.ApplyFlow(profile, sample.Flow_Ls, sample.Flow_M3Min, FlowUnit.LiterPerSecond), applied.Flow);
        Assert.Equal(CalibrationMath.ApplyPower(profile, sample.Power), applied.Power);
        Assert.Equal(CalibrationMath.ApplyCurrent(profile, sample.Current), applied.Current);
        Assert.Equal(CalibrationMath.ApplyInletPower(profile, sample.RawP2), applied.InletPower);
        Assert.Equal(CalibrationMath.ApplyEfficiency(profile, sample.RawEta), applied.Efficiency);
        Assert.Equal(CalibrationMath.ApplyVacuum(sample.CorrectH), applied.Vacuum);
    }

    [Fact]
    public void DefaultProfile_IsIdentity_ExceptForRounding()
    {
        // 全是 1.0 的档位只应做取整，不应改变数量级：这也是"默认不修正"的语义。
        var profile = Profile();
        var sample = new CalibrationRawSample(10, 0.6, 100, 1, 50, 20, 30, FlowUnit.LiterPerSecond);

        var applied = CalibrationMath.Apply(profile, sample);

        Assert.Equal(Math.Round(sample.Flow_Ls, 3), applied.Flow, 10);
        Assert.Equal(Math.Round(sample.Power, 3), applied.Power, 10);
        Assert.Equal(Math.Round(sample.Current, 2), applied.Current, 10);
        Assert.Equal(Math.Round(sample.RawP2, 3), applied.InletPower, 10);
        Assert.Equal(Math.Round(sample.RawEta, 3), applied.Efficiency, 10);
        Assert.Equal(Math.Round(sample.CorrectH, 2), applied.Vacuum, 10);
    }
}
