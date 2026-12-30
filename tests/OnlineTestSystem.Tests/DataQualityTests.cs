using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 数据质量处理层：算法正确性、正式测试接入（单点尖峰、连续异常停止判定、传感器冻结报警）
/// 以及算法参数随测试记录追溯。
/// </summary>
public class DataQualityTests
{
    [Fact]
    public void MedianFilter_And_TrimmedMean_SuppressSingleSpike()
    {
        double[] values = { 10, 10, 1000, 10, 10 };

        var filtered = DataQualityProcessor.MedianFilter(values, 3);
        Assert.Equal(10, filtered[2], 6);
        Assert.Equal(10, filtered[4], 6);

        double trimmed = DataQualityProcessor.TrimmedMean(values, 0.34);
        Assert.Equal(10, trimmed, 6);

        double rawMean = values.Average();
        Assert.True(rawMean > 200);
    }

    [Fact]
    public void ProcessSeries_SingleSpike_IsDetectedAndRecordedWithRawPreserved()
    {
        var t0 = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.FromHours(8));
        var values = new[] { 220.0, 220.5, 999.0, 220.2, 220.1 };
        var timestamps = Enumerable.Range(0, values.Length)
            .Select(i => t0.AddMilliseconds(i * 200))
            .ToArray();

        var result = DataQualityProcessor.ProcessSeries(
            new DataQualitySeriesInput("Voltage", values)
            {
                Timestamps = timestamps,
                ElapsedMs = Enumerable.Range(0, values.Length).Select(i => i * 200L).ToArray()
            },
            DataQualityOptions.Default,
            TestSteps.Open,
            "Formal");

        Assert.True(result.IsValidJudgement);
        Assert.Equal(1, result.RejectedCount);
        var spike = result.Samples[2];
        Assert.True(spike.IsOutlier);
        Assert.True(spike.IsDiscarded);
        Assert.Equal(999.0, spike.RawValue);
        Assert.Contains(DataQualityCodes.Spike, spike.Reason);
        Assert.Contains(DataQualityCodes.MadOutlier, spike.Reason);
        Assert.NotEqual(999.0, spike.ProcessedValue);
        Assert.Equal(999.0, values[2]); // 原始数组不被改写

        // 中位数/MAD 过滤后的均值不应被单点尖峰拉偏
        Assert.InRange(result.ProcessedMean, 220.0, 221.0);
        Assert.True(result.RawMean > 300);
        Assert.Contains(result.Alarms, a => a.Code == DataQualityCodes.OutlierDetected);
    }

    [Fact]
    public void ProcessSeries_ConsecutiveOutliers_StopsValidJudgement()
    {
        var reference = new[] { 220.0, 220.2, 219.8, 220.1, 220.0 };
        var values = new[] { 900.0, 905.0, 910.0 };

        var result = DataQualityProcessor.ProcessSeries(
            new DataQualitySeriesInput("Voltage", values) { ReferenceValues = reference },
            DataQualityOptions.Default,
            TestSteps.Open,
            "Formal");

        Assert.False(result.IsValidJudgement);
        Assert.Contains(DataQualityCodes.ConsecutiveOutliers, result.InvalidReason);
        Assert.Equal(3, result.MaxConsecutiveOutliers);
        Assert.True(ParseFlags(result.IssueFlags).HasFlag(DataQualityIssueFlags.ConsecutiveOutliers));
        Assert.Contains(result.Alarms, a => a.Code == DataQualityCodes.ConsecutiveOutliers);
        Assert.Equal(0, result.AcceptedCount);
    }

    [Fact]
    public void ProcessSeries_ConsecutiveIdenticalValues_RaisesSensorFrozenAlarm()
    {
        var values = new[] { 50.0, 50.0, 50.0, 50.0, 50.0 };
        var result = DataQualityProcessor.ProcessSeries(
            new DataQualitySeriesInput("Frequency", values),
            DataQualityOptions.Default,
            TestSteps.Open,
            "Formal");

        Assert.True(result.HasFrozenSensor);
        Assert.Equal(5, result.MaxConsecutiveIdentical);
        Assert.True(ParseFlags(result.IssueFlags).HasFlag(DataQualityIssueFlags.SensorFrozen));
        Assert.All(result.Samples, s => Assert.True(s.Issues.HasFlag(DataQualityIssueFlags.SensorFrozen)));
        var alarm = Assert.Single(result.Alarms, a => a.Code == DataQualityCodes.SensorFrozen);
        Assert.Equal(DataQualityCodes.SeverityCritical, alarm.Severity);
    }

    [Fact]
    public void ProcessSeries_DriftAndRollingStd_AreDetected()
    {
        var values = new[] { 100.0, 102.0, 104.0, 106.0, 108.0 };
        var result = DataQualityProcessor.ProcessSeries(
            new DataQualitySeriesInput("Power", values),
            DataQualityOptions.Default,
            TestSteps.Open,
            "Formal");

        Assert.True(result.RollingStdPct > 2.0);
        Assert.True(result.SlopePctPerSample > 0.5);
        Assert.True(ParseFlags(result.IssueFlags).HasFlag(DataQualityIssueFlags.Drift));
        Assert.True(ParseFlags(result.IssueFlags).HasFlag(DataQualityIssueFlags.RollingStdHigh));
        Assert.Contains(result.Alarms, a => a.Code == DataQualityCodes.Drift);
        Assert.Contains(result.Alarms, a => a.Code == DataQualityCodes.RollingStdHigh);
    }

    [Fact]
    public void TimestampCheck_DetectsDuplicateStaleAndOutOfOrder()
    {
        var t0 = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.FromHours(8));
        var options = DataQualityOptions.Default with { MinValidSamples = 1, MaxConsecutiveIdentical = 10 };

        DataQualitySeriesResult Run(DateTimeOffset[] stamps)
            => DataQualityProcessor.ProcessSeries(
                new DataQualitySeriesInput("Voltage", new[] { 10.0, 10.5 })
                {
                    Timestamps = stamps
                },
                options,
                TestSteps.Open,
                "Formal");

        var duplicate = Run(new[] { t0, t0.AddMilliseconds(5) });
        Assert.True(duplicate.Samples[1].Issues.HasFlag(DataQualityIssueFlags.TimestampDuplicate));
        Assert.True(duplicate.Samples[1].IsDiscarded);
        Assert.Contains(duplicate.Alarms, a => a.Code == DataQualityCodes.TimestampDuplicate);

        var stale = Run(new[] { t0, t0.AddMilliseconds(6000) });
        Assert.True(stale.Samples[1].Issues.HasFlag(DataQualityIssueFlags.TimestampStale));
        Assert.True(stale.Samples[1].IsDiscarded);
        Assert.Contains(stale.Alarms, a => a.Code == DataQualityCodes.TimestampStale);

        var outOfOrder = Run(new[] { t0.AddSeconds(1), t0 });
        Assert.True(outOfOrder.Samples[1].Issues.HasFlag(DataQualityIssueFlags.TimestampOutOfOrder));
        Assert.True(outOfOrder.Samples[1].IsDiscarded);
        Assert.Contains(outOfOrder.Alarms, a => a.Code == DataQualityCodes.TimestampOutOfOrder);
    }

    [Fact]
    public void StreamMonitor_FrozenSensor_AlarmsOncePerEpisode()
    {
        var monitor = new DataQualityStreamMonitor(
            DataQualityOptions.Default with { MaxConsecutiveIdentical = 3 },
            TestSteps.Open,
            "Stability");
        var t0 = DateTimeOffset.Now;

        Assert.Empty(monitor.Observe("Voltage", 220, t0).Alarms);
        Assert.Empty(monitor.Observe("Voltage", 220, t0.AddMilliseconds(200)).Alarms);
        var third = monitor.Observe("Voltage", 220, t0.AddMilliseconds(400));
        Assert.True(third.Issues.HasFlag(DataQualityIssueFlags.SensorFrozen));
        Assert.Contains(third.Alarms, a => a.Code == DataQualityCodes.SensorFrozen);

        // 同一冻结段不重复刷报警
        var fourth = monitor.Observe("Voltage", 220, t0.AddMilliseconds(600));
        Assert.True(fourth.Issues.HasFlag(DataQualityIssueFlags.SensorFrozen));
        Assert.DoesNotContain(fourth.Alarms, a => a.Code == DataQualityCodes.SensorFrozen);
    }

    [Fact]
    public void ReportJson_RoundTrip_PreservesAlgorithmParametersAndResults()
    {
        var options = DataQualityOptions.Default with
        {
            FormalMethod = DataQualityMethod.TrimmedMean,
            MadThreshold = 4.25,
            MaxConsecutiveOutliers = 3,
            RollingWindowSize = 7
        };
        var series = DataQualityProcessor.ProcessSeries(
            new DataQualitySeriesInput("Power", new[] { 690.0, 691.0, 692.0 }),
            options,
            TestSteps.Open,
            "Formal");
        var report = new DataQualityReport
        {
            FormalMethod = options.FormalMethod,
            Options = options,
            IsValidJudgement = true,
            Steps =
            {
                new DataQualityStepReport
                {
                    Step = TestSteps.Open,
                    Stage = "Formal",
                    Series = { series }
                }
            }
        };

        string json = DataQualityReportJson.Serialize(report);
        Assert.DoesNotContain("\"Samples\"", json);
        var loaded = DataQualityReportJson.Deserialize(json);
        Assert.NotNull(loaded);
        Assert.Equal(DataQualityMethod.TrimmedMean, loaded!.FormalMethod);
        Assert.Equal(4.25, loaded.Options.MadThreshold);
        Assert.Equal(3, loaded.Options.MaxConsecutiveOutliers);
        Assert.Equal(7, loaded.Options.RollingWindowSize);
        var loadedSeries = Assert.Single(loaded.Steps).Series[0];
        Assert.Equal(series.ProcessedMean, loadedSeries.ProcessedMean, 6);
        Assert.Equal(series.RawMean, loadedSeries.RawMean, 6);
        Assert.Equal(series.RejectedCount, loadedSeries.RejectedCount);
    }

    [Fact]
    public async Task Engine_SingleSpike_IsRecordedAndRobustMeanKeepsResultOk()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildModel("DQ-SPIKE", qTime: 1);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 第 0 次读取用于稳定等待，随后 3 次为正式采样；把第 2 次正式采样（全局第 3 次读取）变成尖峰。
        int reads = 0;
        var meter = new ScriptedElectricMeter(_ =>
        {
            int index = Interlocked.Increment(ref reads) - 1;
            return index == 3
                ? new ElectricReading(220, 3.45, 99999, 50)
                : new ElectricReading(220, 3.45, 690, 50);
        });
        var engine = CreateEngine(hw, settings, model, meter);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("OK", record!.TestValue);
        var data = engine.LastTestRunData;
        Assert.NotNull(data);
        Assert.NotNull(data!.DataQuality);
        Assert.Equal(DataQualityMethod.MadFilteredMean, data.DataQuality!.FormalMethod);
        Assert.True(data.DataQuality.Options.MadThreshold > 0);

        var rejected = Assert.Single(data.Samples, s => s.Stage == "Formal" && s.Discarded);
        Assert.Equal(99999, rejected.PowerW);
        Assert.NotNull(rejected.ProcessedPowerW);
        Assert.InRange(rejected.ProcessedPowerW!.Value, 680, 700);
        Assert.Contains("Outlier", rejected.DiscardReason);
        Assert.NotEqual(string.Empty, rejected.DataQualityFlags);
        // 处理后汇总值用于判定：功率不应被 99999 拉高
        Assert.InRange(record.TestOpenPower, 600, 800);
        Assert.Contains(data.Events, e => e.Category == "DataQuality" && e.Action == "OutlierDetected");
    }

    [Fact]
    public async Task Engine_ConsecutiveOutliers_StopsValidJudgement()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        // QTime=4 → 3 次稳定参考样本，随后 3 次正式样本全部为离群值
        var model = BuildModel("DQ-CONSEC", qTime: 4);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        int reads = 0;
        var meter = new ScriptedElectricMeter(_ =>
        {
            int index = Interlocked.Increment(ref reads) - 1;
            return index < 3
                ? new ElectricReading(220, 3.45, 690, 50)
                : new ElectricReading(220, 3.45, 50000 + index * 1000, 50);
        });
        var engine = CreateEngine(hw, settings, model, meter);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Contains("data quality", engine.CurrentSnapshot.StepMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(engine.LastTestRunData == null || engine.LastTestRunData.Run.TestValue != "OK");
    }

    [Fact]
    public async Task Engine_FrozenSensor_RaisesAlarmWithoutSilentlyPassing()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildModel("DQ-FROZEN", qTime: 1);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 稳定 1 次 + 正式 3 次完全相同读数 → 达到冻结阈值（4）触发报警
        var meter = new ScriptedElectricMeter(_ => new ElectricReading(220, 3.45, 690, 50));
        var engine = CreateEngine(hw, settings, model, meter);
        var alarms = new List<DataQualityAlarm>();
        engine.DataQualityAlarmRaised += alarm => alarms.Add(alarm);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var frozen = alarms.Where(a => a.Code == DataQualityCodes.SensorFrozen).ToList();
        Assert.NotEmpty(frozen);
        Assert.All(frozen, a => Assert.Equal(DataQualityCodes.SeverityCritical, a.Severity));
        Assert.Contains(frozen, a => a.Signal == "Power");
        Assert.Contains(record!.RecId, engine.LastTestRunData?.Run.RecId ?? string.Empty);
        Assert.Contains(engine.LastTestRunData!.Events,
            e => e.Category == "DataQuality" && e.Action == DataQualityCodes.SensorFrozen);
        Assert.Contains(engine.LastTestRunData.Samples,
            s => s.Stage == "Formal" && s.QualityReason.Contains(DataQualityCodes.SensorFrozen));
    }

    private static DataQualityIssueFlags ParseFlags(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return DataQualityIssueFlags.None;
        return Enum.Parse<DataQualityIssueFlags>(text, ignoreCase: true);
    }

    private static VacuumModelSetting BuildModel(string name, int qTime)
    {
        var model = new VacuumModelSetting
        {
            ModelName = name,
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 5,
            FrequencyTolerancePct = 5,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = qTime,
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

    private static TestEngine CreateEngine(
        HardwareManager hw, AppRuntimeSettings settings, VacuumModelSetting model, IElectricMeter meter)
    {
        var engine = new TestEngine(hw.IO, hw.Pressure, meter, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model,
            settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        return engine;
    }

    private sealed class ScriptedElectricMeter(Func<int, ElectricReading> factory) : IElectricMeter
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<ElectricReading?>(factory(0));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
