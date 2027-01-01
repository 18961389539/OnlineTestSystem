using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>全闭步骤：无孔板，风量/吸入功率/效率按 0 参与判定。</summary>
public sealed class VacuumTestStep : ITestStep
{
    public string StepId => TestSteps.Vac;

    public async Task<StepResult> ExecuteAsync(TestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var model = context.Model;
        var calibration = context.Calibration;
        var record = context.Record;

        if (!await context.ApplyStepChannelsAsync(StepId, cancellationToken))
            return StepResult.Failed(context.L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"));

        if (!await context.WaitPhaseAsync(
                context.L("StepVacuum", "Vacuum Test"),
                TestSteps.Duration(model, StepId),
                cancellationToken))
            return StepResult.Failed(context.LastSampleFailure ?? context.L("ErrPowerOff", "Power Off - Test Fail"));

        var samples = await context.CollectSamplesAsync(
            3, calibration.KShutH, applyShutH: true, cancellationToken);
        if (samples == null)
            return StepResult.Failed(context.LastSampleFailure ?? context.L("ErrSample", "Sample Error - Test Fail"));

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            0, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            model.EffectiveTestVoltage, context.Environment.Temperature, context.Environment.Humidity,
            context.Environment.AtmosphericPressure));

        double hVal = CalibrationMath.ApplyVacuum(res.CorrectH, model.VacuumUnit);
        double vacQ = Math.Round(FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, model.FlowUnit), 2);
        double vacP2 = CalibrationMath.ApplyInletPower(calibration, res.TestP2);
        double vacEta = CalibrationMath.ApplyEfficiency(
            calibration, AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power));
        double vacPower = Math.Round(avgElec.Power, 2);
        double vacCurrent = Math.Round(avgElec.Current, 2);

        context.Measurements.AddRange(new[]
        {
            new StepMeasurement(StepId, JudgeItemKeys.Vacuum, hVal),
            new StepMeasurement(StepId, JudgeItemKeys.Power, vacPower),
            new StepMeasurement(StepId, JudgeItemKeys.Current, vacCurrent),
            new StepMeasurement(StepId, JudgeItemKeys.Flow, vacQ),
            new StepMeasurement(StepId, JudgeItemKeys.InletPower, vacP2),
            new StepMeasurement(StepId, JudgeItemKeys.InletEfficiency, vacEta)
        });

        var limits = model.GetStepLimit(StepId);
        var hStatus = context.JudgeIf(limits, JudgeItemKeys.Vacuum, hVal, limits.VacLo, limits.VacHi);
        context.JudgeIf(limits, JudgeItemKeys.Power, vacPower, limits.PowerLo, limits.PowerHi);
        context.JudgeIf(limits, JudgeItemKeys.Current, vacCurrent, limits.CurLo, limits.CurHi);
        context.JudgeIf(limits, JudgeItemKeys.Flow, vacQ, limits.QLo, limits.QHi);
        context.JudgeIf(limits, JudgeItemKeys.InletPower, vacP2, limits.P2Lo, limits.P2Hi);
        context.JudgeIf(limits, JudgeItemKeys.InletEfficiency, vacEta, limits.EfficLo, limits.EfficHi);

        record.TestVacuum = hVal;
        record.TestVacPower = vacPower;
        record.TestVacCurrent = vacCurrent;
        record.TestVacQ = vacQ;
        record.TestVacP2 = vacP2;
        record.TestVacEta = vacEta;

        context.Publish(context.CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - context.StartedAt).TotalSeconds,
            StepMessage = context.L("StepVacuumFinish", "Vacuum Test Finish"),
            StepIndex = context.StepIndex,
            TotalSteps = context.TotalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            MaxVacuum = MeasuredField.FromValue(hVal, hStatus),
            StepJudgements = context.Judgements.ToArray(),
            StepMeasurements = context.Measurements.ToArray()
        });
        return StepResult.Ok();
    }
}
