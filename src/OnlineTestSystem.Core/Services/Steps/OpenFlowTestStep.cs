using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>全开步骤：孔板 OpenHosize，判六项（含吸入功率/效率）。</summary>
public sealed class OpenFlowTestStep : ITestStep
{
    public string StepId => TestSteps.Open;

    public async Task<StepResult> ExecuteAsync(TestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var model = context.Model;
        var calibration = context.Calibration;
        var record = context.Record;

        if (!await context.ApplyStepChannelsAsync(StepId, cancellationToken))
            return StepResult.Failed(context.L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"));

        if (!await context.WaitPhaseAsync(
                context.L("StepFullOpen", "Full Open Test"),
                TestSteps.Duration(model, StepId),
                cancellationToken))
            return StepResult.Failed(context.LastSampleFailure ?? context.L("ErrPowerOff", "Power Off - Test Fail"));

        double holeSizeMm = TestSteps.HoleSize(model, StepId);
        double holeFactor = CalibrationMath.ResolveHoleFactor(calibration, holeSizeMm);
        var samples = await context.CollectSamplesAsync(
            AirParaCalculator.LegacyReadCount, holeFactor, applyShutH: true, cancellationToken);
        if (samples == null)
            return StepResult.Failed(context.LastSampleFailure ?? context.L("ErrSample", "Sample Error - Test Fail"));

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, model.LegacyDivideMaxHBy3);
        // 旧版口径：TestVolt 取本孔最后一拍原始瞬时电压，额定电压取全局试验电压。
        var res = AirParaCalculator.Compute(new IecComputeInput(
            holeSizeMm,
            samples.Value.LastVoltage, avgElec.Current, avgElec.Power, avgH,
            context.RatedVoltage, context.Environment.Temperature, context.Environment.Humidity,
            context.Environment.AtmosphericPressure,
            OrificePlateThicknessMm: model.OrificePlateThicknessMm), model.Standard);

        // 标准 7.3.7.5：η = P2 / P1（P1 为修正后输入功率 CorrectPow）。
        double rawEta = AirParaCalculator.RecomputeEta(res.TestP2, res.CorrectPow);

        // 系数作用点统一走 CalibrationMath：标定页的试算预览用的是同一份实现，
        // 界面另写一遍必然与实际判定漂移。
        // 乘完/换算完再按数据库列小数位取整（风量/电流/P2/效率/真空度 2 位，功率 1 位）。
        double qVal = CalibrationMath.RoundFlow(
            CalibrationMath.ApplyFlow(calibration, res.TestQ_Ls, res.TestQ_M3Min, model.FlowUnit));
        double pVal = CalibrationMath.RoundPower(CalibrationMath.ApplyPower(calibration, res.CorrectPow));
        double curVal = CalibrationMath.RoundCurrent(CalibrationMath.ApplyCurrent(calibration, avgElec.Current));
        double vacVal = CalibrationMath.RoundVacuum(CalibrationMath.ApplyVacuum(res.CorrectH, model.VacuumUnit));
        // 全开阶段同样能算出吸入功率与效率（同一组压力/功率/孔径），以前只是没记录。
        double openP2 = CalibrationMath.RoundInletPower(CalibrationMath.ApplyInletPower(calibration, res.TestP2));
        double openEta = CalibrationMath.RoundEfficiency(CalibrationMath.ApplyEfficiency(calibration, rawEta));

        // 美标 ASTM F558-21 9.3 空气功率 AP = 0.117354 × CFM × inH₂O：
        // 全开档同样是一个孔板工况点，计入最大空气功率，不能只统计效率档。
        double openAirWatts = FlowUnitConverter.AirWatts(
            FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, FlowUnit.Cfm),
            FlowUnitConverter.VacuumFromKpa(res.CorrectH, PressureUnit.InH2O));
        context.ExportAirWatts = Math.Max(context.ExportAirWatts, openAirWatts);

        // 多孔全曲线点：记录的是已按老程序列精度取整的落库值，与 APRecdetail 口径一致。
        context.CurvePoints.Add(new LegacyCurvePoint(holeSizeMm, qVal, openP2, openEta));

        // 留存"系数生效前"的一组读数：标定页据此做 What-If，不改任何判定路径。
        // 孔径系数已乘进采样压力，这里按同一公式除回去留一份未乘孔径系数的样本，
        // 并记录孔板直径，供试算预览按新旧标定档的孔径系数重算。
        double rawAvgH = holeFactor > 0 ? avgH / holeFactor : avgH;
        var rawSampleRes = AirParaCalculator.Compute(new IecComputeInput(
            holeSizeMm, samples.Value.LastVoltage, avgElec.Current, avgElec.Power, rawAvgH,
            context.RatedVoltage, context.Environment.Temperature, context.Environment.Humidity,
            context.Environment.AtmosphericPressure,
            OrificePlateThicknessMm: model.OrificePlateThicknessMm), model.Standard);
        context.LastRawSample = new CalibrationRawSample(
            Flow_Ls: rawSampleRes.TestQ_Ls,
            Flow_M3Min: rawSampleRes.TestQ_M3Min,
            // 样本中的 Power 与落库功率同口径：标准修正后的输入功率 P1（未乘标定系数）。
            Power: rawSampleRes.CorrectPow,
            Current: avgElec.Current,
            RawP2: rawSampleRes.TestP2,
            RawEta: AirParaCalculator.RecomputeEta(rawSampleRes.TestP2, rawSampleRes.CorrectPow),
            CorrectH: rawSampleRes.CorrectH,
            FlowUnit: model.FlowUnit,
            HoleSizeMm: holeSizeMm,
            FlowCorrectionFactor: rawSampleRes.FlowCorrectionFactor,
            IsAstm: rawSampleRes.IsAstm,
            AstmCs: rawSampleRes.AstmCs,
            AstmBtInHg: rawSampleRes.AstmBtInHg,
            RecordedAt: DateTime.Now,
            ModelName: model.ModelName,
            SerialNumber: record.Sn,
            OrificePlateThicknessMm: model.OrificePlateThicknessMm);

        // 先记录逐项实测值：仅测量模式下不产生判定（JudgeIf 返回 NotTested），
        // 测量区仍需要展示这些数字，不能因为没判定就显示空行。
        context.Measurements.AddRange(new[]
        {
            new StepMeasurement(StepId, JudgeItemKeys.Flow, qVal),
            new StepMeasurement(StepId, JudgeItemKeys.Power, pVal),
            new StepMeasurement(StepId, JudgeItemKeys.Current, curVal),
            new StepMeasurement(StepId, JudgeItemKeys.Vacuum, vacVal),
            new StepMeasurement(StepId, JudgeItemKeys.InletPower, openP2),
            new StepMeasurement(StepId, JudgeItemKeys.InletEfficiency, openEta)
        });

        var limits = model.GetStepLimit(StepId);
        var qStatus = context.JudgeIf(limits, JudgeItemKeys.Flow, qVal, limits.QLo, limits.QHi);
        var pStatus = context.JudgeIf(limits, JudgeItemKeys.Power, pVal, limits.PowerLo, limits.PowerHi);
        var cStatus = context.JudgeIf(limits, JudgeItemKeys.Current, curVal, limits.CurLo, limits.CurHi);
        context.JudgeIf(limits, JudgeItemKeys.Vacuum, vacVal, limits.VacLo, limits.VacHi);
        context.JudgeIf(limits, JudgeItemKeys.InletPower, openP2, limits.P2Lo, limits.P2Hi);
        context.JudgeIf(limits, JudgeItemKeys.InletEfficiency, openEta, limits.EfficLo, limits.EfficHi);

        record.TestQ = qVal;
        record.TestOpenPower = pVal;
        record.TestOpenCurrent = curVal;
        record.TestOpenVac = vacVal;
        record.TestOpenP2 = openP2;
        record.TestOpenEta = openEta;

        context.Publish(context.CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - context.StartedAt).TotalSeconds,
            StepMessage = context.L("StepFullOpenFinish", "Full Open Test Finish"),
            StepIndex = context.StepIndex,
            TotalSteps = context.TotalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            OpenFlow = MeasuredField.FromValue(qVal, qStatus),
            OpenPower = MeasuredField.FromValue(pVal, pStatus),
            OpenCurrent = MeasuredField.FromValue(curVal, cStatus),
            StepJudgements = context.Judgements.ToArray(),
            StepMeasurements = context.Measurements.ToArray()
        });
        return StepResult.Ok();
    }
}
