using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

public class AirParaCalculatorTests
{
    [Fact]
    public void ComputeIec_MatchesVb6Formula_ForStandardOpenPoint()
    {
        var input = new IecComputeInput(
            HoleSizeMm: 50,
            TestVolt: 220,
            TestCurrent: 3.45,
            TestPower: 690,
            TestH: 1.85,
            RatedVoltage: 220,
            RoomTempC: 20,
            RoomHumiRh: 60,
            RoomPressKpa: 101.3);

        var res = AirParaCalculator.ComputeIec(input);

        // 手工代入 VB6 公式对拍:
        // prh = 0.001*(0.44 - 60*(2.32 + 0.212*20 + 0.00028*8000)) = -0.52756
        // dM = (101.3 - 0.52756)/101.3 * (293/293) = 0.99479210266...
        // f = dM^(-0.67), CorrectH = 1.85 * f
        Assert.InRange(res.CorrectH, 1.855, 1.858);
        Assert.InRange(res.TestQ_Ls, 64.5, 65.5);
        Assert.Equal(res.TestQ_Ls * 0.06, res.TestQ_M3Min, 6);
        Assert.Equal(res.CorrectH * res.TestQ_Ls, res.TestP2, 6);
        Assert.Equal((res.TestP2 / 690.0) * 100.0, res.TestEta, 6);
    }

    [Fact]
    public void ComputeIec_WithoutVoltageCorrection_IgnoresVrvVm_ForAstmBranch()
    {
        IecComputeInput Input(double rated, double test, bool applyVoltage) => new(
            HoleSizeMm: 50, TestVolt: test, TestCurrent: 3.45, TestPower: 690, TestH: 1.85,
            RatedVoltage: rated, RoomTempC: 20, RoomHumiRh: 60, RoomPressKpa: 101.3,
            ApplyVoltageCorrection: applyVoltage);

        var noCorrectionMismatch = AirParaCalculator.ComputeIec(Input(230, 210, applyVoltage: false));
        var noCorrectionReference = AirParaCalculator.ComputeIec(Input(210, 210, applyVoltage: false));
        var withCorrection = AirParaCalculator.ComputeIec(Input(230, 210, applyVoltage: true));

        Assert.Equal(noCorrectionReference.CorrectH, noCorrectionMismatch.CorrectH, 9);
        Assert.Equal(noCorrectionReference.TestQ_Ls, noCorrectionMismatch.TestQ_Ls, 9);
        Assert.Equal(noCorrectionReference.TestP2, noCorrectionMismatch.TestP2, 9);
        Assert.Equal(noCorrectionReference.CorrectPow, noCorrectionMismatch.CorrectPow, 9);
        Assert.NotEqual(withCorrection.CorrectH, noCorrectionMismatch.CorrectH);
        Assert.NotEqual(withCorrection.CorrectPow, noCorrectionMismatch.CorrectPow);
    }

    [Fact]
    public void Resolve_UsesSingleCalibrationProfile_No150VBoundary()
    {
        var profile = new CalibrationProfile { KP2 = 1.06 };

        foreach (double voltage in new[] { 36.0, 120.0, 150.0, 220.0, 380.0 })
        {
            var selection = CalibrationProfileResolver.Resolve(profile, voltage, voltage);
            Assert.Equal(CalibrationProfile.DefaultProfileKey, selection.ProfileKey);
            Assert.Equal(CalibrationSelectionReasons.SingleProfile, selection.SelectionReason);
        }
    }

    [Fact]
    public void AggregateVacuumH_SupportsLegacyTrimmedAverageAndRawMaxModes()
    {
        // 老程序：ReadCount=5 时去掉一个最大值和一个最小值，其余求平均
        var five = new[] { 10.0, 12.0, 11.0, 15.0, 9.0 };
        Assert.Equal((10.0 + 12.0 + 11.0) / 3.0, AirParaCalculator.AggregateVacuumH(five, legacyDivideMaxBy3: true), 6);
        Assert.Equal(15.0, AirParaCalculator.AggregateVacuumH(five, legacyDivideMaxBy3: false), 6);

        // ≤3 个读数时直接平均
        var three = new[] { 10.0, 12.0, 11.0 };
        Assert.Equal(11.0, AirParaCalculator.AggregateVacuumH(three, legacyDivideMaxBy3: true), 6);
        Assert.Equal(12.0, AirParaCalculator.AggregateVacuumH(three, legacyDivideMaxBy3: false), 6);
    }

    [Fact]
    public void JudgeRange_InclusiveBounds()
    {
        Assert.Equal(JudgementStatus.Ok, AirParaCalculator.JudgeRange(10.0, 10.0, 20.0));
        Assert.Equal(JudgementStatus.Ok, AirParaCalculator.JudgeRange(20.0, 10.0, 20.0));
        Assert.Equal(JudgementStatus.Ng, AirParaCalculator.JudgeRange(9.99, 10.0, 20.0));
    }
}
