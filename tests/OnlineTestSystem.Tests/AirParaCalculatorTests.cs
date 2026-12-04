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
    public void SelectCalibrationProfile_SwitchesAt150VBoundary()
    {
        var a = new CalibrationProfile { ProfileKey = "Amend3a", KP2 = 1.06 };
        var b = new CalibrationProfile { ProfileKey = "Amend3b", KP2 = 1.00 };

        Assert.Equal("Amend3b", AirParaCalculator.SelectCalibrationProfile(36, a, b).ProfileKey);
        Assert.Equal("Amend3b", AirParaCalculator.SelectCalibrationProfile(150, a, b).ProfileKey);
        Assert.Equal("Amend3a", AirParaCalculator.SelectCalibrationProfile(220, a, b).ProfileKey);
    }

    [Fact]
    public void AggregateVacuumH_SupportsBothLegacyAndFixedModes()
    {
        var samples = new[] { 10.0, 12.0, 11.0 };
        Assert.Equal(12.0, AirParaCalculator.AggregateVacuumH(samples, legacyDivideMaxBy3: false), 6);
        Assert.Equal(4.0, AirParaCalculator.AggregateVacuumH(samples, legacyDivideMaxBy3: true), 6);
    }

    [Fact]
    public void JudgeRange_InclusiveBounds()
    {
        Assert.Equal(JudgementStatus.Ok, AirParaCalculator.JudgeRange(10.0, 10.0, 20.0));
        Assert.Equal(JudgementStatus.Ok, AirParaCalculator.JudgeRange(20.0, 10.0, 20.0));
        Assert.Equal(JudgementStatus.Ng, AirParaCalculator.JudgeRange(9.99, 10.0, 20.0));
    }
}
