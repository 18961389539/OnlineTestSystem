using System.Diagnostics;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 自适应稳定判断：滑动窗口指标、连续稳定窗口、超时标记、标准固定时长保留，
/// 以及固定等待 vs 自适应等待的 100 次仿真对比。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class AdaptiveStabilityTests
{
    private static StabilityOptions Options(int windowSize = 10, int stableWindows = 3) => new()
    {
        MinWaitMs = 1000,
        MaxWaitMs = 10000,
        WindowSize = windowSize,
        StableWindows = stableWindows,
        PowerFluctuationPct = 1.0,
        VacuumFluctuationPct = 0.5,
        SamplingIntervalMs = 150
    };

    private static StabilitySample Sample(
        double voltage = 220, double current = 3.45, double power = 690,
        double vacuum = 10, double flow = 50, double eta = 60)
        => new(voltage, current, power, vacuum, flow, eta);

    [Fact]
    public void StabilityAnalyzer_ConstantWindow_IsStable()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 5, stableWindows: 1), referenceVoltage: 220);
        for (int i = 0; i < 5; i++) session.AddSample(Sample());

        Assert.True(session.HasFullWindow);
        Assert.True(session.LastEvaluation!.IsStable);
        Assert.True(session.IsStable);
        Assert.Equal(0, session.LastEvaluation.Metrics.PowerCvPct, 6);
        Assert.Equal(0, session.LastEvaluation.Metrics.VacuumRangePct, 6);
    }

    [Fact]
    public void StabilityAnalyzer_PowerFluctuationAboveThreshold_IsUnstable()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 5, stableWindows: 1), referenceVoltage: 220);
        double[] powers = { 690, 710, 680, 700, 720 };
        foreach (double p in powers)
            session.AddSample(Sample(power: p));

        Assert.False(session.LastEvaluation!.IsStable);
        Assert.Contains("PowerCv", session.LastEvaluation.FailedMetrics);
    }

    [Fact]
    public void StabilityAnalyzer_VacuumFluctuationAboveThreshold_IsUnstable()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 5, stableWindows: 1), referenceVoltage: 220);
        double[] vacuums = { 10.0, 10.2, 10.1, 10.3, 10.0 };
        foreach (double v in vacuums)
            session.AddSample(Sample(vacuum: v));

        Assert.False(session.LastEvaluation!.IsStable);
        Assert.Contains("VacuumRange", session.LastEvaluation.FailedMetrics);
    }

    [Fact]
    public void StabilityAnalyzer_CurrentDrift_IsUnstableBySlope()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 5, stableWindows: 1), referenceVoltage: 220);
        double[] currents = { 3.30, 3.34, 3.38, 3.42, 3.46 };
        foreach (double c in currents)
            session.AddSample(Sample(current: c));

        Assert.False(session.LastEvaluation!.IsStable);
        Assert.Contains("CurrentSlope", session.LastEvaluation.FailedMetrics);
    }

    [Fact]
    public void StabilityAnalyzer_EfficiencyWindowShift_IsUnstableByConsistency()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 3, stableWindows: 1), referenceVoltage: 220);
        foreach (double eta in new[] { 60.0, 60.0, 60.0 })
            session.AddSample(Sample(eta: eta));
        Assert.True(session.LastEvaluation!.IsStable);

        foreach (double eta in new[] { 62.0, 62.0, 62.0 })
            session.AddSample(Sample(eta: eta));

        Assert.False(session.LastEvaluation!.IsStable);
        Assert.Contains("EfficiencyConsistency", session.LastEvaluation.FailedMetrics);
    }

    [Fact]
    public void StabilityAnalyzer_VoltageDeviationFromReference_IsUnstable()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 3, stableWindows: 1), referenceVoltage: 220);
        foreach (double v in new[] { 210.0, 210.0, 210.0 })
            session.AddSample(Sample(voltage: v));

        Assert.False(session.LastEvaluation!.IsStable);
        Assert.Contains("VoltageDeviation", session.LastEvaluation.FailedMetrics);
    }

    [Fact]
    public void StabilityAnalyzer_NonFiniteSample_IsUnstable()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 3, stableWindows: 1), referenceVoltage: 220);
        session.AddSample(Sample());
        session.AddSample(Sample(power: double.NaN));
        session.AddSample(Sample());

        Assert.False(session.LastEvaluation!.IsStable);
        Assert.Contains("NonFinite", session.LastEvaluation.FailedMetrics);
    }

    [Fact]
    public void AdaptiveStabilitySession_RequiresConsecutiveStableWindows()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 3, stableWindows: 2), referenceVoltage: 220);
        session.AddSample(Sample());
        session.AddSample(Sample());
        session.AddSample(Sample());
        Assert.True(session.LastEvaluation!.IsStable);
        Assert.Equal(1, session.ConsecutiveStableWindows);
        Assert.False(session.IsStable);

        session.AddSample(Sample());
        Assert.Equal(2, session.ConsecutiveStableWindows);
        Assert.True(session.IsStable);
    }

    [Fact]
    public void AdaptiveStabilitySession_UnstableWindowResetsConsecutiveCount()
    {
        var session = new AdaptiveStabilitySession(Options(windowSize: 3, stableWindows: 2), referenceVoltage: 220);
        session.AddSample(Sample());
        session.AddSample(Sample());
        session.AddSample(Sample());
        session.AddSample(Sample());
        Assert.Equal(2, session.ConsecutiveStableWindows);

        // 窗口滑入一个明显超差的功率点，连续稳定计数归零
        session.AddSample(Sample(power: 800));
        Assert.Equal(0, session.ConsecutiveStableWindows);
        Assert.False(session.IsStable);
    }

    [Fact]
    public void Model_Defaults_MatchInitialTrialValues()
    {
        var model = new VacuumModelSetting();

        Assert.False(model.AdaptiveStabilityEnabled);
        Assert.Equal(1000, model.AdaptiveMinWaitMs);
        Assert.Equal(10000, model.AdaptiveMaxWaitMs);
        Assert.Equal(10, model.AdaptiveWindowSize);
        Assert.Equal(3, model.AdaptiveStableWindows);
        Assert.Equal(1.0, model.AdaptivePowerFluctuationPct);
        Assert.Equal(0.5, model.AdaptiveVacuumFluctuationPct);
        Assert.Equal(150, model.AdaptiveSamplingIntervalMs);
    }

    [Fact]
    public void Model_CopyValuesFrom_CopiesAdaptiveStabilitySettings()
    {
        var source = new VacuumModelSetting
        {
            AdaptiveStabilityEnabled = true,
            AdaptiveStabilitySteps = "Open,Eta1",
            AdaptiveMinWaitMs = 1200,
            AdaptiveMaxWaitMs = 8000,
            AdaptiveWindowSize = 12,
            AdaptiveStableWindows = 4,
            AdaptivePowerFluctuationPct = 0.8,
            AdaptiveVacuumFluctuationPct = 0.4,
            AdaptiveSamplingIntervalMs = 120
        };
        var target = new VacuumModelSetting();

        target.CopyValuesFrom(source);

        Assert.True(target.AdaptiveStabilityEnabled);
        Assert.Equal("Open,Eta1", target.AdaptiveStabilitySteps);
        Assert.Equal(1200, target.AdaptiveMinWaitMs);
        Assert.Equal(8000, target.AdaptiveMaxWaitMs);
        Assert.Equal(12, target.AdaptiveWindowSize);
        Assert.Equal(4, target.AdaptiveStableWindows);
        Assert.Equal(0.8, target.AdaptivePowerFluctuationPct);
        Assert.Equal(0.4, target.AdaptiveVacuumFluctuationPct);
        Assert.Equal(120, target.AdaptiveSamplingIntervalMs);
    }

    [Theory]
    [InlineData(nameof(VacuumModelSetting.AdaptiveMaxWaitMs))]
    [InlineData(nameof(VacuumModelSetting.AdaptiveWindowSize))]
    [InlineData(nameof(VacuumModelSetting.AdaptiveStableWindows))]
    [InlineData(nameof(VacuumModelSetting.AdaptivePowerFluctuationPct))]
    [InlineData(nameof(VacuumModelSetting.AdaptiveVacuumFluctuationPct))]
    [InlineData(nameof(VacuumModelSetting.AdaptiveSamplingIntervalMs))]
    [InlineData(nameof(VacuumModelSetting.AdaptiveStabilitySteps))]
    public void Validator_RejectsInvalidAdaptiveSettings(string field)
    {
        var model = BuildModel(10);
        switch (field)
        {
            case nameof(VacuumModelSetting.AdaptiveMaxWaitMs):
                model.AdaptiveMinWaitMs = 2000;
                model.AdaptiveMaxWaitMs = 1000;
                break;
            case nameof(VacuumModelSetting.AdaptiveWindowSize):
                model.AdaptiveWindowSize = 1;
                break;
            case nameof(VacuumModelSetting.AdaptiveStableWindows):
                model.AdaptiveStableWindows = 0;
                break;
            case nameof(VacuumModelSetting.AdaptivePowerFluctuationPct):
                model.AdaptivePowerFluctuationPct = double.NaN;
                break;
            case nameof(VacuumModelSetting.AdaptiveVacuumFluctuationPct):
                model.AdaptiveVacuumFluctuationPct = 0;
                break;
            case nameof(VacuumModelSetting.AdaptiveSamplingIntervalMs):
                model.AdaptiveSamplingIntervalMs = 0;
                break;
            case nameof(VacuumModelSetting.AdaptiveStabilitySteps):
                model.AdaptiveStabilitySteps = "UnknownStep";
                break;
        }

        var ex = Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(
                model,
                new AppRuntimeSettings { UseMockHardware = true },
                new CalibrationProfile { ProfileKey = "Amend3a" },
                new CalibrationProfile { ProfileKey = "Amend3b" }));

        Assert.Equal(ConfigErrorCodes.InvalidField, ex.Code);
        Assert.Contains(field, ex.Args.Cast<object>().Select(x => x?.ToString()));
    }

    [Fact]
    public void SpecSnapshot_FreezesAdaptiveStabilityConfiguration()
    {
        var model = BuildModel(10);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveStabilitySteps = "Open,Eta1";
        model.AdaptiveMinWaitMs = 1500;
        model.AdaptiveMaxWaitMs = 9000;
        model.AdaptiveWindowSize = 8;
        model.AdaptiveStableWindows = 4;
        model.AdaptivePowerFluctuationPct = 0.9;
        model.AdaptiveVacuumFluctuationPct = 0.3;
        model.AdaptiveSamplingIntervalMs = 120;

        var snapshot = SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" });

        Assert.NotNull(snapshot.AdaptiveStability);
        Assert.True(snapshot.AdaptiveStability!.Enabled);
        Assert.Equal("Open,Eta1", snapshot.AdaptiveStability.AllowedSteps);
        Assert.Equal(1500, snapshot.AdaptiveStability.MinWaitMs);
        Assert.Equal(9000, snapshot.AdaptiveStability.MaxWaitMs);
        Assert.Equal(8, snapshot.AdaptiveStability.WindowSize);
        Assert.Equal(4, snapshot.AdaptiveStability.StableWindows);
        Assert.Equal(0.9, snapshot.AdaptiveStability.PowerFluctuationPct);
        Assert.Equal(0.3, snapshot.AdaptiveStability.VacuumFluctuationPct);
        Assert.Equal(120, snapshot.AdaptiveStability.SamplingIntervalMs);
    }

    [Fact]
    public async Task Engine_AdaptiveStability_StableProduct_ExitsEarlyAndFreezesResult()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(10);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveMinWaitMs = 100;
        model.AdaptiveMaxWaitMs = 5000;
        model.AdaptiveWindowSize = 3;
        model.AdaptiveStableWindows = 2;
        model.AdaptiveSamplingIntervalMs = 20;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var electric = new SequenceElectricMeter(() => new ElectricReading(220, 3.45, 690, 50));
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var started = DateTime.UtcNow;
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);
        var elapsed = DateTime.UtcNow - started;

        Assert.NotNull(record);
        // 固定等待约 9s；自适应应明显提前稳定（并行测试负载下留足余量）
        Assert.True(elapsed < TimeSpan.FromSeconds(8), $"adaptive test took {elapsed.TotalSeconds:0.0}s");

        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        Assert.NotNull(spec);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(TestSteps.Open, stability.Step);
        Assert.Equal(StabilityModes.AdaptiveStable, stability.Mode);
        Assert.True(stability.IsStable);
        Assert.False(stability.TimedOut);
        Assert.True(stability.ElapsedMs < 5000, $"elapsed={stability.ElapsedMs}ms");
        Assert.True(stability.SampleCount >= 4);
        Assert.NotNull(stability.PowerCvPct);
        Assert.Equal(StabilityModes.AdaptiveStable, engine.CurrentSnapshot.StabilityStatus);
        Assert.False(engine.CurrentSnapshot.StabilityTimedOut);

        // 连续稳定采样：气缸动作后边采边判稳定，稳定立即停止，最后 5 拍直接作为正式样本，不再额外采一轮。
        Assert.Equal(1 + stability.SampleCount, electric.ReadCount);
        Assert.Equal(stability.SampleCount, pressure.ReadCount);
        var runData = engine.LastTestRunData;
        Assert.NotNull(runData);
        var stepSamples = runData!.Samples
            .Where(x => string.Equals(x.Step, TestSteps.Open, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var formal = stepSamples.Where(x => x.Stage == "Formal").ToList();
        Assert.Equal(5, formal.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, formal.Select(x => x.Sequence));
        // 尾部 5 拍改标为 Formal，其余仍是 Stability 原始轨迹，不重复落库。
        Assert.Equal(stability.SampleCount - 5, stepSamples.Count(x => x.Stage == "Stability"));
        Assert.All(formal, x => Assert.Equal(690, x.PowerW!.Value, 6));
        Assert.All(formal, x => Assert.Equal(10.0, x.RawPressureKpa!.Value, 6));
    }

    [Fact]
    public async Task Engine_AdaptiveStability_PublishesLiveFlowAndVacuumInSnapshots()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(10);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveMinWaitMs = 100;
        model.AdaptiveMaxWaitMs = 5000;
        model.AdaptiveWindowSize = 3;
        model.AdaptiveStableWindows = 2;
        model.AdaptiveSamplingIntervalMs = 20;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var electric = new SequenceElectricMeter(() => new ElectricReading(220, 3.45, 690, 50));
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var flows = new List<double>();
        var vacuums = new List<double>();
        var gate = new object();
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.LiveFlow is not { } flow || snapshot.LiveVacuum is not { } vacuum) return;
            lock (gate)
            {
                flows.Add(flow);
                vacuums.Add(vacuum);
            }
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.NotEmpty(flows);
        Assert.All(flows, flow => Assert.True(flow > 0));
        Assert.All(vacuums, vacuum => Assert.True(vacuum > 0));
    }

    [Fact]
    public async Task Engine_FixedWait_PublishesLiveFlowAndVacuumDuringFormalSampling()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(1);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var electric = new SequenceElectricMeter(() => new ElectricReading(220, 3.45, 690, 50));
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            DataQualityOptions = new DataQualityOptions { Enabled = false }
        };
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var liveFrames = new List<LiveSnapshot>();
        var gate = new object();
        engine.LiveUpdated += frame =>
        {
            lock (gate) liveFrames.Add(frame);
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // 固定稳定等待仍只读电表（不增加真空表读取次数）；5 拍正式采样各发布一帧带风量/真空度的实时帧。
        Assert.Equal(5, pressure.ReadCount);
        Assert.Equal(5, liveFrames.Count);
        Assert.All(liveFrames, frame =>
        {
            Assert.NotNull(frame.Flow);
            Assert.NotNull(frame.Vacuum);
            Assert.True(frame.Flow > 0);
            Assert.True(frame.Vacuum > 0);
        });
    }

    [Fact]
    public async Task Engine_AdaptiveStability_StopsOnlyAfterLastFiveSamplesAreAlsoStable()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(10);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveMinWaitMs = 0;
        model.AdaptiveMaxWaitMs = 5000;
        model.AdaptiveWindowSize = 3;
        model.AdaptiveStableWindows = 1;
        model.AdaptiveSamplingIntervalMs = 30;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 第 1 次读电表是上电电压检查；连续采样的前 2 拍功率 500W，之后稳定在 690W。
        // 3 点窗口在第 5 拍已判稳，但此时最后 5 点仍包含 500W 瞬态，必须等到第 7 拍最后 5 点全为 690W 才停止。
        int electricReads = 0;
        var electric = new SequenceElectricMeter(() =>
        {
            int n = Interlocked.Increment(ref electricReads);
            double power = n is 2 or 3 ? 500 : 690;
            return new ElectricReading(220, 3.45, power, 50);
        });
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());
        engine.DataQualityOptions = engine.DataQualityOptions with { Enabled = false };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(StabilityModes.AdaptiveStable, stability.Mode);
        // 3 点窗口在第 5 拍已判稳，但最后 5 点仍含瞬态，绝不能在第 5 拍提前停止；
        // 尾窗效率一致性会在瞬态滑出后再确认一拍，至少采满 7 拍才可能停止。
        Assert.True(stability.SampleCount >= 7, $"stopped too early at sample {stability.SampleCount}");
        Assert.Equal(1 + stability.SampleCount, electric.ReadCount);
        Assert.Equal(stability.SampleCount, pressure.ReadCount);

        var formal = engine.LastTestRunData!.Samples
            .Where(x => x.Step == TestSteps.Open && x.Stage == "Formal")
            .OrderBy(x => x.Sequence)
            .ToList();
        Assert.Equal(5, formal.Count);
        Assert.All(formal, x => Assert.Equal(690, x.PowerW!.Value, 6));
    }

    [Fact]
    public async Task Engine_AdaptiveStability_Timeout_UsesLastFiveSamplesAsFormalWithoutExtraSampling()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(5);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveMinWaitMs = 0;
        model.AdaptiveMaxWaitMs = 300;
        model.AdaptiveWindowSize = 3;
        model.AdaptiveStableWindows = 2;
        model.AdaptiveSamplingIntervalMs = 40;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        int reads = 0;
        var electric = new SequenceElectricMeter(() =>
        {
            int n = Interlocked.Increment(ref reads);
            double power = n % 2 == 0 ? 500 : 900;
            return new ElectricReading(220, 3.45, power, 50);
        });
        var pressureReadings = new List<double>();
        var pressure = new SequencePressureMeter(() =>
        {
            double value = 0.1 * (pressureReadings.Count + 1);
            pressureReadings.Add(value);
            return value;
        });
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());
        engine.DataQualityOptions = engine.DataQualityOptions with { Enabled = false };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(StabilityModes.AdaptiveTimeout, stability.Mode);
        Assert.True(stability.TimedOut);
        Assert.InRange(stability.ElapsedMs, 250, 2000);

        // 连续采样到上限直接停止：真空计读取次数 == 稳定阶段样本数，没有额外再采 5 拍正式样本。
        Assert.Equal(stability.SampleCount, pressure.ReadCount);
        Assert.Equal(stability.SampleCount, pressureReadings.Count);
        Assert.Equal(1 + stability.SampleCount, electric.ReadCount);
        Assert.True(pressureReadings.Count >= 5);

        var stepSamples = engine.LastTestRunData!.Samples
            .Where(x => x.Step == TestSteps.Open)
            .ToList();
        var formal = stepSamples.Where(x => x.Stage == "Formal").OrderBy(x => x.Sequence).ToList();
        Assert.Equal(5, formal.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, formal.Select(x => x.Sequence));
        Assert.Equal(stability.SampleCount - 5, stepSamples.Count(x => x.Stage == "Stability"));
        // 超时停止取的就是连续采样的最后 5 个结果（按原始真空度逐点对应）。
        Assert.Equal(pressureReadings.TakeLast(5), formal.Select(x => x.RawPressureKpa!.Value));
        Assert.Equal("StabilityTimeout", formal[^1].QualityReason);
    }

    [Fact]
    public async Task Engine_AdaptiveStability_UnstableProduct_TimesOutAndMarksUnstable()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(5);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveMinWaitMs = 100;
        model.AdaptiveMaxWaitMs = 300;
        model.AdaptiveWindowSize = 3;
        model.AdaptiveStableWindows = 2;
        model.AdaptiveSamplingIntervalMs = 30;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        int reads = 0;
        var electric = new SequenceElectricMeter(() =>
        {
            int n = Interlocked.Increment(ref reads);
            // 功率在 500/900W 间大幅摆动，永远达不到 1% 稳定阈值
            double power = n % 2 == 0 ? 500 : 900;
            return new ElectricReading(220, 3.45, power, 50);
        });
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());
        // 本用例的「功率 500/900 交替」只为触发自适应不稳定；正式采样沿用同一交替序列时，
        // 数据质量层的离群检测会随稳定阶段样本数的奇偶变化而偶发判整步无效，与用例意图无关，故关闭。
        engine.DataQualityOptions = engine.DataQualityOptions with { Enabled = false };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        Assert.NotNull(spec);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(StabilityModes.AdaptiveTimeout, stability.Mode);
        Assert.False(stability.IsStable);
        Assert.True(stability.TimedOut);
        // 最大等待 300ms：允许调度抖动，但必须远小于固定等待（BuildModel(5) 约 5s）。
        Assert.InRange(stability.ElapsedMs, 250, 2000);
        Assert.True(engine.CurrentSnapshot.StabilityTimedOut);
        Assert.Equal(StabilityModes.AdaptiveTimeout, engine.CurrentSnapshot.StabilityStatus);
    }

    [Fact]
    public async Task Engine_AdaptiveStabilityDisabled_PreservesFixedWait()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(1);
        model.AdaptiveStabilityEnabled = false;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var electric = new SequenceElectricMeter(() => new ElectricReading(220, 3.45, 690, 50));
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(StabilityModes.Fixed, stability.Mode);
        Assert.True(stability.IsStable);
        Assert.Equal(1000, stability.ElapsedMs);
    }

    [Fact]
    public async Task Engine_AdaptiveStabilityEnabledButStepNotAllowed_PreservesFixedWait()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(1);
        model.AdaptiveStabilityEnabled = true;
        model.AdaptiveStabilitySteps = TestSteps.Vac; // Open 未列入允许范围
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var electric = new SequenceElectricMeter(() => new ElectricReading(220, 3.45, 690, 50));
        var pressure = new SequencePressureMeter(() => 10.0);
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(StabilityModes.Fixed, stability.Mode);
    }

    [Fact]
    public async Task Engine_FixedWait_CompensatesMeterReadLatencyToKeepOneSecondCadence()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildModel(3); // waitSec = 3 - 1 = 2 个 1 秒稳定节拍
        model.AdaptiveStabilityEnabled = false;
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 前 3 次电表读取（上电电压检查 + 2 拍稳定等待）各耗时 300ms：
        // 旧写法「读表 300ms + Task.Delay(1000)」节拍约 1300ms；新调度应保持约 1000ms 起始间隔。
        var electric = new SlowRecordingElectricMeter(
            new ElectricReading(220, 3.45, 690, 50), slowReads: 3, delayMs: 300);
        var engine = new TestEngine(hw.IO, hw.Pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var ticks = electric.GetReadTicks();
        Assert.True(ticks.Count >= 3, $"expected power-on + 2 stability reads, got {ticks.Count}");
        double gapMs = Stopwatch.GetElapsedTime(ticks[1], ticks[2]).TotalMilliseconds;
        Assert.InRange(gapMs, 850, 1180);

        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        var stability = Assert.Single(spec!.StabilityResults);
        Assert.Equal(StabilityModes.Fixed, stability.Mode);
        // 固定等待总时长口径不变：仍按配方占满 waitSec 秒（不因补偿读表耗时提前进入正式采样）。
        Assert.Equal(2000, stability.ElapsedMs);
    }

    /// <summary>
    /// 100 次同一样机仿真：固定等待 vs 自适应等待的节拍、P95、离散度与错误提前稳定次数。
    /// 目标：平均节拍降低 15% 以上，重复性不降低；实际设备仍需现场验证。
    /// </summary>
    [Fact]
    public void Simulation_FixedVsAdaptive_100Runs_MeetsCycleTimeAndRepeatabilityTargets()
    {
        const int runs = 100;
        const int fixedWaitMs = 9000; // 对应 QTime=10s 的固定等待（targetSeconds - 1）
        const int formalSamplingMs = 400;
        var options = Options(windowSize: 10, stableWindows: 3);
        var fixedCycles = new double[runs];
        var adaptiveCycles = new double[runs];
        var fixedMeasuredPower = new double[runs];
        var adaptiveMeasuredPower = new double[runs];
        int earlyStableCount = 0;
        const double trueSettleMs = 2000; // 仿真产品约 2s 后真正稳定

        for (int run = 0; run < runs; run++)
        {
            var random = new Random(12345 + run);
            var session = new AdaptiveStabilitySession(options, referenceVoltage: 220);
            int adaptiveWaitMs = options.MaxWaitMs;

            for (int t = 0; t <= options.MaxWaitMs; t += options.SamplingIntervalMs)
            {
                // 上电后衰减到稳态：power 690W / current 3.45A / vacuum 10kPa，叠加 ±0.2% 噪声
                double decay = Math.Exp(-t / 700.0);
                double power = 690 * (1 + 0.25 * decay + (random.NextDouble() - 0.5) * 0.004);
                double current = 3.45 * (1 + 0.25 * decay + (random.NextDouble() - 0.5) * 0.004);
                double vacuum = 10 * (1 + 0.15 * decay + (random.NextDouble() - 0.5) * 0.004);
                double voltage = 220 * (1 + (random.NextDouble() - 0.5) * 0.002);
                double flow = 50 * (1 + 0.15 * decay);
                double eta = 60 * (1 + 0.10 * decay);
                session.AddSample(new StabilitySample(voltage, current, power, vacuum, flow, eta));

                if (session.IsStable && t >= options.MinWaitMs)
                {
                    adaptiveWaitMs = t;
                    break;
                }
            }

            if (adaptiveWaitMs < trueSettleMs)
                earlyStableCount++;

            fixedCycles[run] = fixedWaitMs + formalSamplingMs;
            adaptiveCycles[run] = adaptiveWaitMs + formalSamplingMs;

            // 正式采样取稳态附近 3 点平均（与引擎正式采样口径一致）
            double fixedSum = 0, adaptiveSum = 0;
            for (int i = 0; i < 3; i++)
            {
                fixedSum += 690 * (1 + 0.25 * Math.Exp(-(fixedWaitMs + i * 200) / 700.0)
                                   + (random.NextDouble() - 0.5) * 0.004);
                adaptiveSum += 690 * (1 + 0.25 * Math.Exp(-(adaptiveWaitMs + i * 200) / 700.0)
                                     + (random.NextDouble() - 0.5) * 0.004);
            }
            fixedMeasuredPower[run] = fixedSum / 3;
            adaptiveMeasuredPower[run] = adaptiveSum / 3;
        }

        static double Mean(double[] values) => values.Average();
        static double Std(double[] values)
        {
            double mean = values.Average();
            return Math.Sqrt(values.Average(x => (x - mean) * (x - mean)));
        }
        static double P95(double[] values)
        {
            var sorted = values.OrderBy(x => x).ToArray();
            int index = (int)Math.Ceiling(sorted.Length * 0.95) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }

        double fixedMean = Mean(fixedCycles);
        double adaptiveMean = Mean(adaptiveCycles);
        double fixedP95 = P95(fixedCycles);
        double adaptiveP95 = P95(adaptiveCycles);
        double adaptiveStd = Std(adaptiveCycles);
        double fixedPowerStd = Std(fixedMeasuredPower);
        double adaptivePowerStd = Std(adaptiveMeasuredPower);
        double fixedPowerMaxDev = fixedMeasuredPower.Max() - fixedMeasuredPower.Min();
        double adaptivePowerMaxDev = adaptiveMeasuredPower.Max() - adaptiveMeasuredPower.Min();

        Assert.Equal(0, earlyStableCount);
        Assert.True(adaptiveMean <= fixedMean * 0.85,
            $"adaptive mean {adaptiveMean:0}ms should be <= 85% of fixed {fixedMean:0}ms");
        Assert.True(adaptiveP95 < fixedP95);
        Assert.True(adaptiveStd < 2000, $"adaptive cycle std {adaptiveStd:0}ms should stay bounded");
        // 重复性不降低：自适应与固定等待的功率离散度处于同一量级（允许少量残余衰减差异）
        Assert.True(adaptivePowerStd <= fixedPowerStd * 1.5 + 0.5,
            $"adaptive power std {adaptivePowerStd:0.000} vs fixed {fixedPowerStd:0.000}");
        Assert.True(adaptivePowerMaxDev <= fixedPowerMaxDev * 1.5 + 1.0,
            $"adaptive power max deviation {adaptivePowerMaxDev:0.000} vs fixed {fixedPowerMaxDev:0.000}");
    }

    private static VacuumModelSetting BuildModel(int qTimeSeconds)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "STAB-TEST",
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 1.0,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = qTimeSeconds,
            OpenHosize = 50,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0;
            limit.PowerHi = 1_000_000;
            limit.CurLo = 0;
            limit.CurHi = 1_000;
            limit.QLo = 0;
            limit.QHi = 1_000_000;
            limit.VacLo = 0;
            limit.VacHi = 1_000_000;
            limit.P2Lo = 0;
            limit.P2Hi = 1_000_000;
            limit.EfficLo = 0;
            limit.EfficHi = 1_000_000;
        }
        return model;
    }

    private static CalibrationProfile Amend3a() => new() { ProfileKey = "Amend3a", StandardVoltage = 220 };
    private static CalibrationProfile Amend3b() => new() { ProfileKey = "Amend3b", StandardVoltage = 120 };

    /// <summary>前 slowReads 次读取各延迟 delayMs，并记录每次读取起始时间戳（用于验证固定等待节拍）。</summary>
    private sealed class SlowRecordingElectricMeter(
        ElectricReading reading, int slowReads, int delayMs) : IElectricMeter
    {
        private readonly object _gate = new();
        private readonly List<long> _readTicks = new();
        private int _reads;

        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public IReadOnlyList<long> GetReadTicks()
        {
            lock (_gate) return _readTicks.ToArray();
        }

        public async Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            int index;
            lock (_gate)
            {
                _readTicks.Add(Stopwatch.GetTimestamp());
                index = _reads++;
            }
            if (index < slowReads)
                await Task.Delay(delayMs, ct);
            return reading;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SequenceElectricMeter(Func<ElectricReading> factory) : IElectricMeter
    {
        private int _reads;
        public int ReadCount => Volatile.Read(ref _reads);
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult<ElectricReading?>(factory());
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SequencePressureMeter(Func<double> factory) : IPressureMeter
    {
        private int _reads;
        public int ReadCount => Volatile.Read(ref _reads);
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<double?> ReadPressureAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult<double?>(factory());
        }
        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default)
            => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
