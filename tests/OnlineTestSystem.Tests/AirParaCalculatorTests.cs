using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

public class AirParaCalculatorTests
{
    [Fact]
    public void ComputeIec_MatchesIecStandardFormula_ForStandardOpenPoint()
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

        // IEC 60312-1 / IEC 62885-2 / GB/T 38048.2 7.3.7.3 + 7.3.7.5：
        // h = hm·Dm^-0.67·(Vrv/Vm)^1.33；q(B 法) = α·0.032·d²·√h；
        // P1 = P1m·Dm^-0.5·(Vrv/Vm)^2；P2 = h·q；η = P2/P1。
        double prh = 0.001 * (0.44 - 60 * (2.32 + 0.212 * 20 + 0.00028 * Math.Pow(20, 3)));
        double dM = ((101.3 + prh) / 101.3) * (293.0 / 293.0);
        double expectedH = 1.85 * Math.Pow(dM, -0.67);
        double expectedQ = AirParaCalculator.ComputeFlowLps(50, expectedH);
        double expectedP2 = expectedH * expectedQ;
        double expectedP1 = 690 * Math.Pow(dM, -0.5);
        double expectedEta = expectedP2 / expectedP1 * 100.0;

        Assert.Equal(expectedH, res.CorrectH, 9);
        Assert.Equal(expectedQ, res.TestQ_Ls, 9);
        Assert.Equal(1.0, res.FlowCorrectionFactor, 9);
        Assert.Equal(res.TestQ_Ls * 0.06, res.TestQ_M3Min, 6);
        Assert.Equal(res.CorrectH * res.TestQ_Ls, res.TestP2, 6);
        Assert.Equal(expectedP1, res.CorrectPow, 9);
        Assert.Equal(expectedEta, res.TestEta, 9);
    }

    [Fact]
    public void ComputeFlowLps_UsesOrificePlateThickness()
    {
        const double hole = 50;
        const double h = 10;
        double q2 = AirParaCalculator.ComputeFlowLps(hole, h);
        double q3 = AirParaCalculator.ComputeFlowLps(hole, h, 3.0);
        double expectedQ2 = (0.595 + 0.0776 * 2.0 / hole - 0.0017 * h) * 0.032 * hole * hole * Math.Sqrt(h);
        double expectedQ3 = (0.595 + 0.0776 * 3.0 / hole - 0.0017 * h) * 0.032 * hole * hole * Math.Sqrt(h);

        Assert.Equal(expectedQ2, q2, 12);
        Assert.Equal(expectedQ3, q3, 12);
        Assert.NotEqual(q2, q3);
        // 非正或非有限厚度不产生 NaN 风量。
        Assert.Equal(0, AirParaCalculator.ComputeFlowLps(hole, h, 0));
        Assert.Equal(0, AirParaCalculator.ComputeFlowLps(hole, h, -1));
        Assert.Equal(0, AirParaCalculator.ComputeFlowLps(hole, h, double.NaN));
    }

    [Fact]
    public void ComputeIec_ThreadsOrificePlateThicknessIntoFlow()
    {
        IecComputeInput Input(double thickness) => new(
            HoleSizeMm: 50, TestVolt: 220, TestCurrent: 3.45, TestPower: 690, TestH: 1.85,
            RatedVoltage: 220, RoomTempC: 20, RoomHumiRh: 60, RoomPressKpa: 101.3,
            OrificePlateThicknessMm: thickness);

        var baseline = AirParaCalculator.ComputeIec(Input(AirParaCalculator.DefaultOrificePlateThicknessMm));
        var thicker = AirParaCalculator.ComputeIec(Input(3.5));

        Assert.Equal(baseline.CorrectH, thicker.CorrectH, 12);
        Assert.True(thicker.TestQ_Ls > baseline.TestQ_Ls);
        Assert.Equal(thicker.CorrectH * thicker.TestQ_Ls, thicker.TestP2, 9);
    }

    [Fact]
    public void ComputeIec_WithoutVoltageCorrection_IgnoresVrvVm()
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
    public void ComputeAstm_K1_MatchesF558_21Table1()
    {
        // ASTM F558-21 表 1：K1 = (A·r² − B)/(r² − C)，
        // r = (0.4912·Bt − 0.03607·h)/(0.4912·Bt)，Bt 为 inHg，h 为未修正真空度（inH₂O）。
        const double btInHg = 29.5;
        const double hInH2O = 6.0;
        (double HoleIn, double A, double B, double C)[] rows =
        {
            (2.5, 0.5660, 0.59024, 1.0400),
            (2.0, 0.5757, 0.5853, 1.0157),
            (1.5, 0.5719, 0.5820, 1.0165),
            (1.0, 0.5687, 0.5785, 1.0146),
            (0.5, 0.5694, 0.5786, 1.0138),
            (0.25, 0.5575, 0.5955, 1.0468),
        };

        double r = (0.4912 * btInHg - 0.03607 * hInH2O) / (0.4912 * btInHg);
        double r2 = r * r;
        foreach (var row in rows)
        {
            double expected = (row.A * r2 - row.B) / (r2 - row.C);
            double actual = AirParaCalculator.ResolveAstmK1(row.HoleIn * 25.4, hInH2O, btInHg);
            Assert.Equal(expected, actual, 9);
        }
    }

    [Fact]
    public void ComputeAstm_UsesAirPowerConstantAndCorrectedInputPower()
    {
        var input = new IecComputeInput(
            HoleSizeMm: 50.8, TestVolt: 120, TestCurrent: 5.6, TestPower: 690, TestH: 4.25,
            RatedVoltage: 120, RoomTempC: 27, RoomHumiRh: 68, RoomPressKpa: 100.4);

        var res = AirParaCalculator.ComputeAstm(input);

        double cfm = res.TestQ_Ls * FlowUnitConverter.LiterPerSecondToCfm;
        double hsInH2O = res.CorrectH * FlowUnitConverter.KpaToInH2O;
        // ASTM F558-21 9.3：AP = 0.117354·Q(cfm)·hs(inH₂O)
        Assert.Equal(0.117354 * cfm * hsInH2O, res.TestP2, 9);
        Assert.Equal(res.TestP2, FlowUnitConverter.AirWatts(cfm, hsInH2O), 9);
        // 9.1.3：Ps = Cp·P；η = AP/Ps×100
        Assert.Equal(res.TestP2 / res.CorrectPow * 100.0, res.TestEta, 9);
        Assert.True(res.CorrectPow > 0);
        Assert.NotEqual(690.0, res.CorrectPow);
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
