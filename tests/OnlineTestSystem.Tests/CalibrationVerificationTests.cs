using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

public class CalibrationVerificationTests
{
    [Theory]
    [InlineData(100, 104.9, 5, true, 4.9)]
    [InlineData(100, 105.0, 5, true, 5.0)]
    [InlineData(100, 105.1, 5, false, 5.1)]
    [InlineData(250, 250, 1, true, 0)]
    [InlineData(100, 0, 100, true, 100)]
    public void Evaluate_ComputesRelativeDeviationAndPass(
        double reference, double measured, double tolerance,
        bool expectedPass, double expectedDeviation)
    {
        var result = CalibrationVerificationEvaluator.Evaluate(reference, measured, tolerance);

        Assert.Equal(expectedPass, result.Passed);
        Assert.Equal(expectedDeviation, result.DeviationPct, 6);
    }

    [Fact]
    public void Evaluate_FailingCase_ReportsDeviationAndFail()
    {
        var result = CalibrationVerificationEvaluator.Evaluate(100, 90, 5);

        Assert.False(result.Passed);
        Assert.Equal(10.0, result.DeviationPct, 6);
    }

    [Theory]
    [InlineData(0, 10, 5)]
    [InlineData(-1, 10, 5)]
    [InlineData(100, -1, 5)]
    [InlineData(100, 10, 0)]
    [InlineData(100, 10, -1)]
    [InlineData(100, 10, 101)]
    [InlineData(double.NaN, 10, 5)]
    public void Evaluate_RejectsInvalidInputs(double reference, double measured, double tolerance)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CalibrationVerificationEvaluator.Evaluate(reference, measured, tolerance));
    }

    [Fact]
    public void UnitFor_FollowsBoxStandard()
    {
        Assert.Equal("kPa", CalibrationVerificationItems.UnitFor(CalibrationVerificationItems.Vacuum, TestBox.B));
        Assert.Equal("inH2O", CalibrationVerificationItems.UnitFor(CalibrationVerificationItems.Vacuum, TestBox.A));
        Assert.Equal("L/s", CalibrationVerificationItems.UnitFor(CalibrationVerificationItems.Flow, TestBox.B));
        Assert.Equal("CFM", CalibrationVerificationItems.UnitFor(CalibrationVerificationItems.Flow, TestBox.A));
        Assert.Equal("W", CalibrationVerificationItems.UnitFor(CalibrationVerificationItems.OpenPower, TestBox.A));
        Assert.Equal("A", CalibrationVerificationItems.UnitFor(CalibrationVerificationItems.OpenCurrent, TestBox.B));
    }

    [Fact]
    public void AuditActions_IncludesSeparateVerificationAction()
    {
        Assert.Contains(AuditActions.CalibrationVerification, AuditActions.All);
        Assert.NotEqual(AuditActions.SaveCalibration, AuditActions.CalibrationVerification);
    }
}
