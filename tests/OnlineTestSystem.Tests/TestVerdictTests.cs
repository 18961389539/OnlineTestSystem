using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 测试终态（v3.8）验收：任何无法证明“全部步骤完成、全部判定项有效”的情况不得输出 OK。
/// </summary>
public class TestVerdictTests
{
    private static TestVerdictInput Input(
        int planned = 1,
        int completed = 1,
        int required = 4,
        int actual = 4,
        int invalid = 0,
        int missing = 0,
        bool failed = false,
        bool declared = false,
        bool declaredSteps = true,
        bool equipment = false) => new(
        planned, completed, required, actual, invalid, missing,
        failed, declared, declaredSteps, equipment);

    [Fact]
    public void AllJudgedItemsOff_IsMeasurementOnly_NotPassed()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(required: 0, actual: 0));

        Assert.Equal(TestVerdict.NotTested, result.Verdict);
        Assert.Equal(TestVerdictReasonCodes.MeasurementOnly, result.ReasonCode);
        Assert.False(result.IsPassed);
    }

    [Fact]
    public void PlannedFiveButCompletedFour_IsIncomplete()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(planned: 5, completed: 4));

        Assert.Equal(TestVerdict.Incomplete, result.Verdict);
        Assert.Equal(TestVerdictReasonCodes.PlannedStepsIncomplete, result.ReasonCode);
    }

    [Fact]
    public void NaNOrInfinityMeasurement_IsInvalid()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(invalid: 2));

        Assert.Equal(TestVerdict.Invalid, result.Verdict);
        Assert.Equal(TestVerdictReasonCodes.InvalidMeasurement, result.ReasonCode);
    }

    [Fact]
    public void MissingJudgedItem_IsIncomplete()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(required: 6, actual: 5, missing: 1));

        Assert.Equal(TestVerdict.Incomplete, result.Verdict);
        Assert.Equal(TestVerdictReasonCodes.MissingJudgement, result.ReasonCode);
    }

    [Fact]
    public void DeclaredValuesWithoutRequiredStep_IsIncomplete()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(declared: true, declaredSteps: false));

        Assert.Equal(TestVerdict.Incomplete, result.Verdict);
        Assert.Equal(TestVerdictReasonCodes.DeclaredStepNotExecuted, result.ReasonCode);
    }

    [Fact]
    public void EquipmentError_HasHighestPriority()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(equipment: true, invalid: 3, missing: 2));

        Assert.Equal(TestVerdict.EquipmentError, result.Verdict);
    }

    [Fact]
    public void FullyCoveredOkJudgements_IsPassed()
    {
        var result = TestVerdictEvaluator.Evaluate(Input());

        Assert.Equal(TestVerdict.Passed, result.Verdict);
    }

    [Fact]
    public void AnyNgJudgement_IsFailed()
    {
        var result = TestVerdictEvaluator.Evaluate(Input(failed: true));

        Assert.Equal(TestVerdict.Failed, result.Verdict);
    }

    [Fact]
    public void ExplicitNone_DoesNotFallBackToDefaultJudgedItems()
    {
        var limit = new ModelStepLimit { Step = TestSteps.Open, JudgedItems = TestSteps.None };

        Assert.Empty(limit.EffectiveItems);
        Assert.False(limit.IsJudged(JudgeItemKeys.Power));
    }

    [Fact]
    public void CountMissing_DetectsUnproducedConfiguredItems()
    {
        var model = new VacuumModelSetting { ModelName = "VERDICT-MODEL" };
        model.EnsureStepLimits();
        var steps = new[] { TestSteps.Open };
        var actual = new List<StepJudgement>
        {
            new(TestSteps.Open, JudgeItemKeys.Power, 10, 0, 100, JudgementStatus.Ok)
        };

        int required = TestVerdictEvaluator.CountRequiredJudgements(model, steps);
        int missing = TestVerdictEvaluator.CountMissingJudgements(model, steps, actual);

        Assert.True(required > 1);
        Assert.Equal(required - 1, missing);
    }

    [Fact]
    public async Task MeasurementOnlyMode_RecordsDataButNeverOutputsOk()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MEASURE-ONLY",
            MeasurementOnlyMode = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            NgTime = 1
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi,
            hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("NG", record.TestValue);
        Assert.Equal(nameof(TestVerdict.NotTested), record.TestVerdict);
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        Assert.Equal(nameof(TestVerdict.NotTested), snapshot!.TestVerdict);
        Assert.Equal(0, snapshot.RequiredJudgementCount);
        Assert.Equal(0, snapshot.ActualJudgementCount);
    }

    [Fact]
    public async Task NormalTest_RecordsPassedVerdictAndCoverage()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-VERDICT-PASS",
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            QTime = 1,
            VacTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            NgTime = 1
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi,
            hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue);
        Assert.Equal(nameof(TestVerdict.Passed), record.TestVerdict);
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        Assert.Equal(snapshot!.PlannedStepCount, snapshot.CompletedStepCount);
        Assert.Equal(snapshot.RequiredJudgementCount, snapshot.ActualJudgementCount);
    }

    [Fact]
    public void Validator_RejectsDeclaredValuesWithoutRequiredStep()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "VERDICT-DECL",
            DeclaredValuesParticipateInJudgement = true,
            DeclaredInputPowerW = 500,
            EnableOpenTest = false,
            EnableVacTest = true
        };

        var ex = Assert.Throws<TestConfigurationException>(() => TestConfigurationValidator.Validate(
            model, new AppRuntimeSettings(), new CalibrationProfile(), new CalibrationProfile()));

        Assert.Equal(ConfigErrorCodes.InvalidField, ex.Code);
    }

    [Fact]
    public void Validator_RejectsMeasurementOnlyWithDeclaredJudgement()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "VERDICT-MIXED",
            MeasurementOnlyMode = true,
            DeclaredValuesParticipateInJudgement = true,
            EnableOpenTest = true,
            EnableVacTest = true
        };

        var ex = Assert.Throws<TestConfigurationException>(() => TestConfigurationValidator.Validate(
            model, new AppRuntimeSettings(), new CalibrationProfile(), new CalibrationProfile()));

        Assert.Equal(ConfigErrorCodes.InvalidField, ex.Code);
    }


    [Fact]
    public void Report_ShowsMeasurementOnlyVerdictAndCoverage()
    {
        var model = new VacuumModelSetting { ModelName = "VERDICT-REPORT", MeasurementOnlyMode = true };
        model.EnsureStepLimits();
        var snapshot = SpecSnapshot.From(model, new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3));
        snapshot.TestVerdict = nameof(TestVerdict.NotTested);
        snapshot.TestVerdictReasonCode = TestVerdictReasonCodes.MeasurementOnly;
        snapshot.PlannedStepCount = 2;
        snapshot.CompletedStepCount = 2;
        snapshot.RequiredJudgementCount = 0;
        snapshot.ActualJudgementCount = 0;
        var record = new TestRecord
        {
            RecId = "R-VERDICT",
            Sn = "SN-VERDICT",
            ModelName = "VERDICT-REPORT",
            TestValue = "NG",
            TestVerdict = nameof(TestVerdict.NotTested),
            SpecSnapshotJson = snapshot.ToJson()
        };

        var data = new TestReportDataBuilder().Build(record, ReportTexts.Default);

        Assert.NotNull(data.Verdict);
        Assert.Equal(nameof(TestVerdict.NotTested), data.Verdict!.Verdict);
        Assert.Contains("MEASUREMENT ONLY", data.Verdict.Summary);
        Assert.Equal(2, data.Verdict.PlannedSteps);
        Assert.Equal(0, data.Verdict.RequiredJudgements);
    }

}
