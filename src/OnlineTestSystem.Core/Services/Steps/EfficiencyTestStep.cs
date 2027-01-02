using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 效率档步骤（效率1/2/3）。三档的差异只有孔板、时长、通道组合和记录字段，
/// 通过构造时传入的 <see cref="TestSteps.Eta1"/> / <see cref="TestSteps.Eta2"/> / <see cref="TestSteps.Eta3"/> 区分。
/// </summary>
public sealed class EfficiencyTestStep : ITestStep
{
    public EfficiencyTestStep(string stepId)
    {
        if (!TestSteps.IsEfficiency(stepId))
            throw new ArgumentException($"'{stepId}' is not an efficiency test step.", nameof(stepId));
        StepId = stepId;
    }

    public string StepId { get; }

    public async Task<StepResult> ExecuteAsync(TestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var model = context.Model;
        var calibration = context.Calibration;
        var record = context.Record;

        if (!await context.ApplyStepChannelsAsync(StepId, cancellationToken))
            return StepResult.Failed(context.L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"));

        if (!await context.WaitPhaseAsync(
                Label(context),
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
            holeSizeMm, samples.Value.LastVoltage, avgElec.Current, avgElec.Power, avgH,
            context.RatedVoltage, context.Environment.Temperature, context.Environment.Humidity,
            context.Environment.AtmosphericPressure,
            OrificePlateThicknessMm: model.OrificePlateThicknessMm), model.Standard);

        // 落库/判定按列小数位取整（吸入功率/效率/风量/真空度/电流 2 位，功率 1 位）。
        double p2 = CalibrationMath.RoundInletPower(CalibrationMath.ApplyInletPower(calibration, res.TestP2));
        // 标准 7.3.7.5：效率 η = P2 / P1（P1 为修正后输入功率 CorrectPow）；
        // 效率分子必须用未乘 KP2 的原始 TestP2（KP2 只校准显示/判定的吸入功率）。
        double eta = CalibrationMath.RoundEfficiency(CalibrationMath.ApplyEfficiency(
            calibration, AirParaCalculator.RecomputeEta(res.TestP2, res.CorrectPow)));
        // 标准 7.3.7.5 / ASTM F558-21 9.1.3：输入功率取标准修正后的 P1。
        double power = CalibrationMath.RoundPower(res.CorrectPow);
        double current = CalibrationMath.RoundCurrent(avgElec.Current);
        // 效率档风量按配方单位（L/s / m³/min / CFM）换算；KOpenQ 是全开风量专属系数，不作用于效率档。
        // 真空度按标准单位（国标/欧标 kPa，美标 inH₂O）换算后记录与判定。
        double flow = CalibrationMath.RoundFlow(
            FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, model.FlowUnit));
        // 老程序落库的真空度是密度/电压修正后的 CorrectH（美标为 inH₂O），不是原始压力。
        double vacuum = CalibrationMath.RoundVacuum(
            CalibrationMath.ApplyVacuum(res.CorrectH, model.VacuumUnit));

        // 美标 ASTM F558-21 9.3 空气功率 AP = 0.117354 × CFM × inH₂O，取各效率档最大值
        double airWatts = FlowUnitConverter.AirWatts(
            FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, FlowUnit.Cfm),
            FlowUnitConverter.VacuumFromKpa(res.CorrectH, PressureUnit.InH2O));
        context.ExportAirWatts = Math.Max(context.ExportAirWatts, airWatts);

        AssignEfficiencyRecord(record, StepId, p2, eta, power, current, flow, vacuum);
        context.CurvePoints.Add(new LegacyCurvePoint(holeSizeMm, flow, p2, eta));

        context.Measurements.AddRange(new[]
        {
            new StepMeasurement(StepId, JudgeItemKeys.InletPower, p2),
            new StepMeasurement(StepId, JudgeItemKeys.InletEfficiency, eta),
            new StepMeasurement(StepId, JudgeItemKeys.Power, power),
            new StepMeasurement(StepId, JudgeItemKeys.Current, current),
            new StepMeasurement(StepId, JudgeItemKeys.Flow, flow),
            new StepMeasurement(StepId, JudgeItemKeys.Vacuum, vacuum)
        });

        var limits = model.GetStepLimit(StepId);
        context.JudgeIf(limits, JudgeItemKeys.InletPower, p2, limits.P2Lo, limits.P2Hi);
        context.JudgeIf(limits, JudgeItemKeys.InletEfficiency, eta, limits.EfficLo, limits.EfficHi);
        context.JudgeIf(limits, JudgeItemKeys.Power, power, limits.PowerLo, limits.PowerHi);
        context.JudgeIf(limits, JudgeItemKeys.Current, current, limits.CurLo, limits.CurHi);
        context.JudgeIf(limits, JudgeItemKeys.Flow, flow, limits.QLo, limits.QHi);
        context.JudgeIf(limits, JudgeItemKeys.Vacuum, vacuum, limits.VacLo, limits.VacHi);

        // 旧规则是「效率1 无条件赋值，2/3 只在更大时覆盖」，隐含了固定顺序。
        // 顺序可配后改成「第一个执行到的效率档无条件赋值」，语义与默认顺序完全一致。
        if (string.IsNullOrEmpty(context.ExportStep) || p2 > context.ExportP)
        {
            context.ExportP = p2;
            context.ExportEta = eta;
            context.ExportStep = StepId;
        }

        var exportLimits = model.GetStepLimit(context.ExportStep);
        var p2Flag = context.FlagIf(
            exportLimits, JudgeItemKeys.InletPower, context.ExportP, exportLimits.P2Lo, exportLimits.P2Hi);
        var etaFlag = context.FlagIf(
            exportLimits, JudgeItemKeys.InletEfficiency, context.ExportEta, exportLimits.EfficLo, exportLimits.EfficHi);

        context.Publish(context.CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - context.StartedAt).TotalSeconds,
            StepMessage = FinishMessage(context),
            StepIndex = context.StepIndex,
            TotalSteps = context.TotalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            InletPower = MeasuredField.FromValue(context.ExportP, p2Flag),
            InletEfficiency = MeasuredField.FromValue(context.ExportEta, etaFlag),
            InletLimitStep = context.ExportStep,
            StepJudgements = context.Judgements.ToArray(),
            StepMeasurements = context.Measurements.ToArray()
        });
        return StepResult.Ok();
    }

    private string Label(TestContext context) => StepId switch
    {
        TestSteps.Eta1 => context.L("StepEfficiency1", "Efficiency 1 Test"),
        TestSteps.Eta2 => context.L("StepEfficiency2", "Efficiency 2 Test"),
        _ => context.L("StepEfficiency3", "Efficiency 3 Test")
    };

    private string FinishMessage(TestContext context) => StepId switch
    {
        TestSteps.Eta1 => context.L("StepEfficiencyFinish", "Efficiency Test Finish"),
        TestSteps.Eta2 => context.L("StepEfficiency2Finish", "Efficiency 2 Test Finish"),
        _ => context.L("StepEfficiency3Finish", "Efficiency 3 Test Finish")
    };

    /// <summary>三档效率各自写自己的记录字段，不能混用（报告与回算都按这些列取数）。</summary>
    private static void AssignEfficiencyRecord(
        TestRecord record, string step,
        double p2, double eta, double power, double current, double flow, double vacuum)
    {
        switch (step)
        {
            case TestSteps.Eta1:
                record.TestP2 = p2;
                record.TestEta = eta;
                record.TestPow1 = power;
                record.TestCur1 = current;
                record.TestQ1 = flow;
                record.TestVacuum1 = vacuum;
                break;
            case TestSteps.Eta2:
                record.TestP22 = p2;
                record.TestEta2 = eta;
                record.TestPow2 = power;
                record.TestCur2 = current;
                record.TestQ2 = flow;
                record.TestVacuum2 = vacuum;
                break;
            case TestSteps.Eta3:
                record.TestP3 = p2;
                record.TestEta3 = eta;
                record.TestPow3 = power;
                record.TestCur3 = current;
                record.TestQ3 = flow;
                record.TestVacuum3 = vacuum;
                break;
        }
    }
}
