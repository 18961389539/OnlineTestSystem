using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// P1 稳定性算法与 GC 优化验收：
/// · 稳定性分析器改用固定容量环形缓冲区与预分配指标数组，判定与旧实现完全一致，10 万次评估无指标数组分配；
/// · 数据质量处理器用 Span / 池化缓冲区，标记与旧实现一致，分配量显著下降；
/// · 流监视器用环形缓冲区，观察值快照独立，不污染稳定阶段参考基线。
/// </summary>
public class StabilityAndDataQualityAllocationTests
{
    // ── StabilityAnalyzer ─────────────────────────────────────────────────

    [Fact]
    public void StabilityAnalyzer_FixedBuffers_ExposeOnlyWindowSizedScratchArrays()
    {
        var analyzer = new StabilityAnalyzer(Options(10), referenceVoltage: 220);
        var fields = typeof(StabilityAnalyzer)
            .GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Where(f => f.FieldType == typeof(double[]))
            .ToList();
        Assert.Equal(6, fields.Count);
        Assert.All(fields, f => Assert.Equal(10, ((double[])f.GetValue(analyzer)!).Length));
    }

    [Fact]
    public void StabilityAnalyzer_MatchesLegacyImplementation_ForBoundaryAndRandomWindows()
    {
        var rng = new Random(20261231);
        var configurations = new[]
        {
            (Window: 1, Reference: (double?)null),
            (Window: 2, Reference: 220.0),
            (Window: 3, Reference: 220.0),
            (Window: 5, Reference: 220.0),
            (Window: 10, Reference: 220.0),
            (Window: 7, Reference: (double?)null)
        };

        foreach (var (window, reference) in configurations)
        {
            var options = Options(window);
            var actualAnalyzer = new StabilityAnalyzer(options, reference);
            var legacyAnalyzer = new LegacyStabilityAnalyzer(options, reference);

            // 逐点喂入并评估：随机波动 + 临界阈值附近 + 非有限值 + 效率窗口跳变。
            for (int step = 0; step < 400; step++)
            {
                StabilitySample sample = step switch
                {
                    17 when window >= 2 => new StabilitySample(double.NaN, 3.45, 690, 10, 50, 60),
                    39 when window >= 2 => new StabilitySample(220, double.PositiveInfinity, 690, 10, 50, 60),
                    61 when window >= 3 => MakeSample(220, 3.45 + 0.004 * (step % 2), 690, 10, 50, 72, rng),
                    _ => MakeSample(220, 3.45, 690, 10, 50, 60, rng)
                };

                actualAnalyzer.AddSample(sample);
                legacyAnalyzer.AddSample(sample);

                bool actualHas = actualAnalyzer.TryEvaluate(out var actual);
                bool legacyHas = legacyAnalyzer.TryEvaluate(out var legacy);
                Assert.Equal(legacyHas, actualHas);
                Assert.Equal(legacyAnalyzer.WindowCount, actualAnalyzer.WindowCount);
                Assert.Equal(legacyAnalyzer.SampleCount, actualAnalyzer.SampleCount);

                if (!legacyHas)
                {
                    Assert.Equal(legacy.Metrics, actual.Metrics);
                    Assert.Empty(actual.FailedMetrics);
                    continue;
                }

                Assert.Equal(legacy.IsStable, actual.IsStable);
                Assert.Equal(legacy.FailedMetrics, actual.FailedMetrics);
                if (legacy.FailedMetrics.Contains("NonFinite"))
                {
                    Assert.All(new[]
                    {
                        actual.Metrics.VoltageRangePct, actual.Metrics.VoltageDeviationPct,
                        actual.Metrics.CurrentStdPct, actual.Metrics.CurrentSlopePct,
                        actual.Metrics.PowerCvPct, actual.Metrics.VacuumRangePct,
                        actual.Metrics.VacuumStdPct, actual.Metrics.FlowSlopePct,
                        actual.Metrics.EfficiencyConsistencyPct
                    }, v => Assert.True(double.IsNaN(v)));
                }
                else
                {
                    // 公式与计算顺序保持一致，指标应逐位相同。
                    Assert.Equal(legacy.Metrics, actual.Metrics);
                }

                if (step == 120 && window >= 2)
                {
                    actualAnalyzer.Reset();
                    legacyAnalyzer.Reset();
                    Assert.False(actualAnalyzer.HasFullWindow);
                    Assert.False(legacyAnalyzer.HasFullWindow);
                    Assert.Equal(0, actualAnalyzer.WindowCount);
                }
            }
        }
    }

    [Fact]
    public void StabilityAnalyzer_100kEvaluations_AllocationsReducedAtLeast80Percent()
    {
        var options = Options(10);
        static StabilitySample Steady(int i) => new(
            220 + (i % 3) * 0.001,
            3.45 + (i % 2) * 0.0005,
            690 + (i % 4) * 0.001,
            10 + (i % 2) * 0.0002,
            50 + (i % 3) * 0.001,
            60 + (i % 2) * 0.001);

        var actual = new StabilityAnalyzer(options, 220);
        var legacy = new LegacyStabilityAnalyzer(options, 220);
        for (int i = 0; i < 10; i++)
        {
            actual.AddSample(Steady(i));
            legacy.AddSample(Steady(i));
        }

        const int iterations = 100_000;
        for (int i = 0; i < 50; i++) actual.TryEvaluate(out _);
        for (int i = 0; i < 50; i++) legacy.TryEvaluate(out _);

        double sink = 0;
        long beforeActual = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            actual.TryEvaluate(out var evaluation);
            sink += evaluation.Metrics.PowerCvPct;
        }
        long actualBytes = GC.GetAllocatedBytesForCurrentThread() - beforeActual;

        long beforeLegacy = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            legacy.TryEvaluate(out var evaluation);
            sink += evaluation.Metrics.PowerCvPct;
        }
        long legacyBytes = GC.GetAllocatedBytesForCurrentThread() - beforeLegacy;

        double reduction = 1.0 - (double)actualBytes / Math.Max(1, legacyBytes);
        Console.WriteLine(
            $"BENCH stability 100k eval: new={actualBytes / 1024.0 / 1024.0:F1}MB " +
            $"legacy={legacyBytes / 1024.0 / 1024.0:F1}MB reduction={reduction:P1} sink={sink:F2}");
        Assert.True(actualBytes < 32L * 1024 * 1024,
            $"单次评估不应再创建 7 个数组，100k 次分配 {actualBytes} 字节");
        Assert.True(reduction >= 0.80, $"内存分配降幅 {reduction:P1} 未达到 80%");
    }

    // ── DataQualityProcessor / StreamMonitor ─────────────────────────────

    [Theory]
    [InlineData(DataQualityMethod.None)]
    [InlineData(DataQualityMethod.Mean)]
    [InlineData(DataQualityMethod.Median)]
    [InlineData(DataQualityMethod.TrimmedMean)]
    [InlineData(DataQualityMethod.MadFilteredMean)]
    public void ProcessSeries_MatchesLegacy_OnTypicalSeries(DataQualityMethod method)
    {
        var options = DataQualityOptions.Default with { FormalMethod = method };
        CompareSeries(options, ScenarioTypical(), includeReference: true);
    }

    [Fact]
    public void ProcessSeries_MatchesLegacy_OnEdgeScenarios()
    {
        var options = DataQualityOptions.Default;
        CompareSeries(options, ScenarioSpikeAndConsecutive(), includeReference: false);
        CompareSeries(options with { InvalidateOnFrozenSensor = true }, ScenarioFrozen(), includeReference: false);
        CompareSeries(options with { MinValidSamples = 1 }, ScenarioTimestamps(), includeReference: false);
        CompareSeries(options with { MinValidSamples = 1 }, ScenarioNonFinite(), includeReference: false);
        CompareSeries(options with { FormalMethod = DataQualityMethod.Median }, ScenarioDrift(), includeReference: true);
        CompareSeries(options, ScenarioReferenceBaseline(), includeReference: true);
    }

    [Fact]
    public void ProcessSeries_DoesNotModifyInputOrReferenceArrays()
    {
        var values = new[] { 220.0, 220.4, 999.0, 220.1, 220.2, 220.3 };
        var reference = new[] { 220.0, 220.2, 219.9, 220.1, 220.3 };
        var valuesCopy = values.ToArray();
        var referenceCopy = reference.ToArray();

        var result = DataQualityProcessor.ProcessSeries(
            new DataQualitySeriesInput("Voltage", values) { ReferenceValues = reference },
            DataQualityOptions.Default,
            TestSteps.Open,
            "Formal");

        Assert.Equal(valuesCopy, values);
        Assert.Equal(referenceCopy, reference);
        Assert.Contains(result.Samples, s => s.IsOutlier && s.RawValue == 999.0);
    }

    [Fact]
    public void ProcessSeries_AllocationsReducedAtLeast50Percent_WhileFlagsMatchLegacy()
    {
        var values = ScenarioTypical();
        var reference = Enumerable.Range(0, 30).Select(i => 220.0 + Math.Sin(i * 0.3) * 0.12).ToArray();
        var timestamps = Enumerable.Range(0, values.Length)
            .Select(i => new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.FromHours(8)).AddMilliseconds(i * 200))
            .ToArray();
        var elapsed = Enumerable.Range(0, values.Length).Select(i => i * 200L).ToArray();
        var input = new DataQualitySeriesInput("Voltage", values)
        {
            ReferenceValues = reference,
            Timestamps = timestamps,
            ElapsedMs = elapsed
        };

        // 预热并让 ArrayPool 进入稳定状态，同时确认结果一致。
        for (int i = 0; i < 10; i++)
        {
            var actual = DataQualityProcessor.ProcessSeries(input, DataQualityOptions.Default, "Open", "Formal");
            var legacy = LegacyDataQuality.ProcessSeries(input, DataQualityOptions.Default, "Open", "Formal");
            Assert.Equal(legacy.IssueFlags, actual.IssueFlags);
        }

        const int iterations = 500;
        double sink = 0;
        long beforeActual = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            var result = DataQualityProcessor.ProcessSeries(input, DataQualityOptions.Default, "Open", "Formal");
            sink += result.ProcessedMean;
        }
        long actualBytes = GC.GetAllocatedBytesForCurrentThread() - beforeActual;

        long beforeLegacy = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            var result = LegacyDataQuality.ProcessSeries(input, DataQualityOptions.Default, "Open", "Formal");
            sink += result.ProcessedMean;
        }
        long legacyBytes = GC.GetAllocatedBytesForCurrentThread() - beforeLegacy;

        double reduction = 1.0 - (double)actualBytes / Math.Max(1, legacyBytes);
        Console.WriteLine(
            $"BENCH dataquality {iterations} series: new={actualBytes / 1024.0:F1}KB " +
            $"legacy={legacyBytes / 1024.0:F1}KB reduction={reduction:P1} sink={sink:F2}");
        Assert.True(reduction >= 0.50, $"数据质量处理分配降幅 {reduction:P1} 未达到 50%");
    }

    [Fact]
    public void StreamMonitor_RingBuffer_MatchesLegacy_AndSnapshotsAreIsolated()
    {
        var options = DataQualityOptions.Default with { RollingWindowSize = 5, MaxConsecutiveIdentical = 3 };
        var actual = new DataQualityStreamMonitor(options, TestSteps.Open, "Stability");
        var legacy = new LegacyStreamMonitor(options, TestSteps.Open, "Stability");
        var t0 = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.FromHours(8));

        for (int i = 0; i < 120; i++)
        {
            double value = i switch
            {
                15 => double.NaN,
                30 => 50,
                > 80 and < 90 => 50, // 冻结段
                _ => 220 + Math.Sin(i * 0.4) * 0.25 + i * 0.01
            };
            DateTimeOffset ts = i == 40 ? t0.AddMilliseconds(i * 200 - 5000) : t0.AddMilliseconds(i * 200);
            var a = actual.Observe("Voltage", value, ts, i * 200L);
            var l = legacy.Observe("Voltage", value, ts, i * 200L);
            Assert.Equal(l.Sequence, a.Sequence);
            Assert.Equal(l.Issues, a.Issues);
            Assert.Equal(l.ConsecutiveIdentical, a.ConsecutiveIdentical);
            Assert.Equal(l.RollingStdPct, a.RollingStdPct);
            Assert.Equal(l.SlopePctPerSample, a.SlopePctPerSample);
            Assert.Equal(l.Alarms.Select(x => x.Code), a.Alarms.Select(x => x.Code));
        }

        const int iterations = 20_000;
        long beforeActual = GC.GetAllocatedBytesForCurrentThread();
        var sink = actual.GetObservedValues("Voltage");
        for (int i = 0; i < iterations; i++)
        {
            var obs = actual.Observe("Stream", 100 + (i % 7) * 0.01, t0.AddMilliseconds(1000 + i * 200L));
            sink = obs.Signal.Length > 0 ? sink : Array.Empty<double>();
        }
        long actualBytes = GC.GetAllocatedBytesForCurrentThread() - beforeActual;

        long beforeLegacy = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            var obs = legacy.Observe("Stream", 100 + (i % 7) * 0.01, t0.AddMilliseconds(1000 + i * 200L));
            sink = obs.Signal.Length > 0 ? sink : Array.Empty<double>();
        }
        long legacyBytes = GC.GetAllocatedBytesForCurrentThread() - beforeLegacy;
        double reduction = 1.0 - (double)actualBytes / Math.Max(1, legacyBytes);
        Console.WriteLine(
            $"BENCH stream monitor {iterations} obs: new={actualBytes / 1024.0:F1}KB " +
            $"legacy={legacyBytes / 1024.0:F1}KB reduction={reduction:P1} len={sink.Length}");
        Assert.True(reduction >= 0.50, $"流监视器分配降幅 {reduction:P1} 未达到 50%");

        // 参考基线快照独立：后续观测与调用方修改快照不得反向污染内部窗口或已有基线。
        var baseline = actual.GetObservedValues("Voltage");
        var baselineCopy = baseline.ToArray();
        Assert.True(baseline.Length > 0);
        actual.Observe("Voltage", 999.0, t0.AddSeconds(1000));
        actual.Observe("Voltage", 999.0, t0.AddSeconds(1001));
        Assert.Equal(baselineCopy, baseline);
        baseline[0] = -12345;
        var fresh = actual.GetObservedValues("Voltage");
        Assert.DoesNotContain(-12345, fresh);
        Assert.Equal(999.0, fresh[^1]);
    }

    private static void CompareSeries(DataQualityOptions options, double[] values, bool includeReference)
    {
        var reference = includeReference
            ? new[] { 220.0, 220.1, 219.9, 220.2, 220.0, 219.8 }
            : null;
        var timestamps = Enumerable.Range(0, values.Length)
            .Select(i => new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.FromHours(8)).AddMilliseconds(i * 220))
            .ToArray();
        var elapsed = Enumerable.Range(0, values.Length).Select(i => i * 220L).ToArray();
        var input = new DataQualitySeriesInput("Voltage", values)
        {
            ReferenceValues = reference,
            Timestamps = timestamps,
            ElapsedMs = elapsed
        };

        var expected = LegacyDataQuality.ProcessSeries(input, options, TestSteps.Open, "Formal");
        var actual = DataQualityProcessor.ProcessSeries(input, options, TestSteps.Open, "Formal");

        Assert.Equal(expected.SampleCount, actual.SampleCount);
        Assert.Equal(expected.AcceptedCount, actual.AcceptedCount);
        Assert.Equal(expected.RejectedCount, actual.RejectedCount);
        Assert.Equal(expected.IssueFlags, actual.IssueFlags);
        Assert.Equal(expected.IsValidJudgement, actual.IsValidJudgement);
        Assert.Equal(expected.InvalidReason, actual.InvalidReason);
        Assert.Equal(expected.MaxConsecutiveOutliers, actual.MaxConsecutiveOutliers);
        Assert.Equal(expected.MaxConsecutiveIdentical, actual.MaxConsecutiveIdentical);
        Assert.Equal(expected.HasFrozenSensor, actual.HasFrozenSensor);
        Assert.Equal(expected.RawMean, actual.RawMean, 10);
        Assert.Equal(expected.ProcessedMean, actual.ProcessedMean, 10);
        Assert.Equal(expected.Median, actual.Median, 10);
        Assert.Equal(expected.TrimmedMean, actual.TrimmedMean, 10);
        if (expected.MadScale.HasValue) Assert.Equal(expected.MadScale.Value, actual.MadScale!.Value, 10);
        else Assert.Null(actual.MadScale);
        if (expected.RollingStdPct.HasValue) Assert.Equal(expected.RollingStdPct.Value, actual.RollingStdPct!.Value, 10);
        else Assert.Null(actual.RollingStdPct);
        if (expected.SlopePctPerSample.HasValue)
            Assert.Equal(expected.SlopePctPerSample.Value, actual.SlopePctPerSample!.Value, 10);
        else Assert.Null(actual.SlopePctPerSample);

        Assert.Equal(expected.Samples.Count, actual.Samples.Count);
        for (int i = 0; i < expected.Samples.Count; i++)
        {
            var e = expected.Samples[i];
            var a = actual.Samples[i];
            Assert.Equal(e.Sequence, a.Sequence);
            Assert.Equal(e.IsOutlier, a.IsOutlier);
            Assert.Equal(e.IsDiscarded, a.IsDiscarded);
            Assert.Equal(e.Issues, a.Issues);
            Assert.Equal(e.Reason, a.Reason);
            Assert.Equal(e.RawValue, a.RawValue, 10);
            Assert.Equal(e.ProcessedValue, a.ProcessedValue, 10);
            if (e.MedianFilteredValue.HasValue)
                Assert.Equal(e.MedianFilteredValue.Value, a.MedianFilteredValue!.Value, 10);
            else Assert.Null(a.MedianFilteredValue);
            if (e.MadScore.HasValue) Assert.Equal(e.MadScore.Value, a.MadScore!.Value, 10);
            else Assert.Null(a.MadScore);
        }
        Assert.Equal(expected.AcceptedValues.Count, actual.AcceptedValues.Count);
        for (int i = 0; i < expected.AcceptedValues.Count; i++)
            Assert.Equal(expected.AcceptedValues[i], actual.AcceptedValues[i], 10);
        Assert.Equal(expected.ProcessedValues.Count, actual.ProcessedValues.Count);
        for (int i = 0; i < expected.ProcessedValues.Count; i++)
            Assert.Equal(expected.ProcessedValues[i], actual.ProcessedValues[i], 10);
    }

    private static double[] ScenarioTypical()
    {
        var rng = new Random(77);
        var list = new List<double>();
        for (int i = 0; i < 24; i++)
            list.Add(220.0 + Math.Sin(i * 0.35) * 0.08 + (rng.NextDouble() - 0.5) * 0.03);
        list[10] = 222.9; // 单个可控尖峰
        return list.ToArray();
    }

    private static double[] ScenarioSpikeAndConsecutive()
        => new[] { 220.0, 220.1, 219.9, 220.2, 260.0, 265.0, 270.0, 220.1, 220.0, 220.2 };

    private static double[] ScenarioFrozen()
        => new[] { 50.0, 50.0, 50.0, 50.0, 50.0, 50.0 };

    private static double[] ScenarioTimestamps()
        => new[] { 10.0, 10.5, 10.2, 10.6, 10.4 };

    private static double[] ScenarioNonFinite()
        => new[] { 220.0, double.NaN, 220.3, double.PositiveInfinity, 220.1, 220.2 };

    private static double[] ScenarioDrift()
        => new[] { 100.0, 100.8, 101.5, 102.3, 103.0, 103.9, 104.6 };

    private static double[] ScenarioReferenceBaseline()
        => new[] { 220.0, 220.2, 240.0, 220.1, 219.9 };

    private static StabilityOptions Options(int windowSize) => new()
    {
        MinWaitMs = 1000,
        MaxWaitMs = 10000,
        WindowSize = windowSize,
        StableWindows = 2,
        PowerFluctuationPct = 1.0,
        VacuumFluctuationPct = 0.5,
        VoltageFluctuationPct = 1.0,
        CurrentStdPct = 1.5,
        CurrentSlopePct = 0.5,
        FlowSlopePct = 1.0,
        EfficiencyConsistencyPct = 1.0
    };

    private static StabilitySample MakeSample(
        double voltage, double current, double power, double vacuum, double flow, double eta, Random rng)
    {
        double delta = (rng.NextDouble() - 0.5) * 0.004;
        return new StabilitySample(
            voltage + delta,
            current + delta * 0.1,
            power + delta * 0.2,
            vacuum + delta * 0.05,
            flow + delta * 0.15,
            eta + delta * 0.1);
    }

    // ── 旧实现副本（仅供对照测试，不进入生产路径）─────────────────────────

    private sealed class LegacyStabilityAnalyzer
    {
        private readonly Queue<StabilitySample> _window = new();
        private readonly StabilityOptions _options;
        private readonly double? _referenceVoltage;
        private double? _previousEfficiencyMean;

        public LegacyStabilityAnalyzer(StabilityOptions options, double? referenceVoltage = null)
        {
            _options = options;
            _referenceVoltage = referenceVoltage;
        }

        public int SampleCount { get; private set; }
        public int WindowCount => _window.Count;
        public bool HasFullWindow => _window.Count >= _options.WindowSize;

        public void Reset()
        {
            _window.Clear();
            _previousEfficiencyMean = null;
            SampleCount = 0;
        }

        public void AddSample(StabilitySample sample)
        {
            _window.Enqueue(sample);
            SampleCount++;
            while (_window.Count > _options.WindowSize)
                _window.Dequeue();
        }

        public bool TryEvaluate(out StabilityEvaluation evaluation)
        {
            if (_window.Count < _options.WindowSize)
            {
                evaluation = new StabilityEvaluation(
                    false, new StabilityMetrics(0, 0, 0, 0, 0, 0, 0, 0, 0), Array.Empty<string>());
                return false;
            }

            var samples = _window.ToArray();
            bool allFinite = samples.All(s =>
                double.IsFinite(s.Voltage) && double.IsFinite(s.Current) && double.IsFinite(s.Power)
                && double.IsFinite(s.VacuumKpa) && double.IsFinite(s.FlowLs)
                && double.IsFinite(s.InletEfficiencyPct));
            if (!allFinite)
            {
                evaluation = new StabilityEvaluation(
                    false,
                    new StabilityMetrics(
                        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                        double.NaN, double.NaN, double.NaN, double.NaN),
                    new[] { "NonFinite" });
                return true;
            }

            var voltages = samples.Select(s => s.Voltage).ToArray();
            var currents = samples.Select(s => s.Current).ToArray();
            var powers = samples.Select(s => s.Power).ToArray();
            var vacuums = samples.Select(s => s.VacuumKpa).ToArray();
            var flows = samples.Select(s => s.FlowLs).ToArray();
            var efficiencies = samples.Select(s => s.InletEfficiencyPct).ToArray();
            var failed = new List<string>();

            double voltageMean = Mean(voltages);
            double voltageRangePct = RangePct(voltages, voltageMean);
            double voltageDeviationPct = _referenceVoltage is > 0 && double.IsFinite(_referenceVoltage.Value)
                ? Math.Abs(voltageMean - _referenceVoltage.Value) / _referenceVoltage.Value * 100.0 : 0;
            if (voltageRangePct > _options.VoltageFluctuationPct) failed.Add("VoltageRange");
            if (voltageDeviationPct > _options.VoltageFluctuationPct) failed.Add("VoltageDeviation");

            double currentMean = Mean(currents);
            double currentStdPct = StdPct(currents, currentMean);
            double currentSlopePct = SlopePct(currents, currentMean);
            if (currentStdPct > _options.CurrentStdPct) failed.Add("CurrentStd");
            if (currentSlopePct > _options.CurrentSlopePct) failed.Add("CurrentSlope");

            double powerMean = Mean(powers);
            double powerCvPct = StdPct(powers, powerMean);
            if (powerCvPct > _options.PowerFluctuationPct) failed.Add("PowerCv");

            double vacuumMean = Mean(vacuums);
            double vacuumRangePct = RangePct(vacuums, vacuumMean);
            double vacuumStdPct = StdPct(vacuums, vacuumMean);
            if (vacuumRangePct > _options.VacuumFluctuationPct) failed.Add("VacuumRange");
            if (vacuumStdPct > _options.VacuumFluctuationPct) failed.Add("VacuumStd");

            double flowMean = Mean(flows);
            double flowSlopePct = SlopePct(flows, flowMean);
            if (flowSlopePct > _options.FlowSlopePct) failed.Add("FlowSlope");

            double efficiencyMean = Mean(efficiencies);
            double efficiencyWithinPct = StdPct(efficiencies, efficiencyMean);
            double efficiencyWindowShiftPct = _previousEfficiencyMean is > 0
                                              && double.IsFinite(_previousEfficiencyMean.Value)
                                              && efficiencyMean > 0
                ? Math.Abs(efficiencyMean - _previousEfficiencyMean.Value) / _previousEfficiencyMean.Value * 100.0
                : 0;
            double efficiencyConsistencyPct = Math.Max(efficiencyWithinPct, efficiencyWindowShiftPct);
            if (efficiencyConsistencyPct > _options.EfficiencyConsistencyPct) failed.Add("EfficiencyConsistency");
            _previousEfficiencyMean = efficiencyMean;

            var metrics = new StabilityMetrics(
                voltageRangePct, voltageDeviationPct, currentStdPct, currentSlopePct, powerCvPct,
                vacuumRangePct, vacuumStdPct, flowSlopePct, efficiencyConsistencyPct);
            evaluation = new StabilityEvaluation(failed.Count == 0, metrics, failed);
            return true;
        }

        private static double Mean(double[] values) => values.Length == 0 ? 0 : values.Average();
        private static double RangePct(double[] values, double mean)
        {
            double range = values.Max() - values.Min();
            if (Math.Abs(mean) < 1e-9) return range <= 1e-9 ? 0 : 100.0;
            return range / Math.Abs(mean) * 100.0;
        }
        private static double StdPct(double[] values, double mean)
        {
            double variance = values.Sum(v => (v - mean) * (v - mean)) / values.Length;
            double std = Math.Sqrt(variance);
            if (Math.Abs(mean) < 1e-9) return std <= 1e-9 ? 0 : 100.0;
            return std / Math.Abs(mean) * 100.0;
        }
        private static double SlopePct(double[] values, double mean)
        {
            int n = values.Length;
            if (n < 2) return 0;
            double xMean = (n - 1) / 2.0;
            double numerator = 0, denominator = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = i - xMean;
                numerator += dx * (values[i] - mean);
                denominator += dx * dx;
            }
            double slope = denominator > 0 ? numerator / denominator : 0;
            if (Math.Abs(mean) < 1e-9) return Math.Abs(slope) <= 1e-9 ? 0 : 100.0;
            return Math.Abs(slope) / Math.Abs(mean) * 100.0;
        }
    }

    private static class LegacyDataQuality
    {
        private static double Median(IReadOnlyList<double> values)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var sorted = values.ToArray();
            Array.Sort(sorted);
            int mid = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        }

        private static double[] MedianFilter(IReadOnlyList<double> values, int windowSize)
        {
            var source = values ?? Array.Empty<double>();
            var result = new double[source.Count];
            if (source.Count == 0) return result;
            int w = Math.Clamp(windowSize, 1, source.Count);
            if (w % 2 == 0 && w > 1) w--;
            int half = w / 2;
            for (int i = 0; i < source.Count; i++)
            {
                int start = Math.Clamp(i - half, 0, source.Count - w);
                var buffer = new double[w];
                for (int j = 0; j < w; j++) buffer[j] = source[start + j];
                Array.Sort(buffer);
                result[i] = w % 2 == 1 ? buffer[w / 2] : (buffer[w / 2 - 1] + buffer[w / 2]) / 2.0;
            }
            return result;
        }

        private static double TrimmedMean(IReadOnlyList<double> values, double trimFraction)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var sorted = values.ToArray();
            Array.Sort(sorted);
            int n = sorted.Length;
            int k = (int)Math.Floor(n * Math.Clamp(trimFraction, 0, 0.49));
            while (k > 0 && n - 2 * k < 1) k--;
            int count = n - 2 * k;
            double sum = 0;
            for (int i = k; i < k + count; i++) sum += sorted[i];
            return sum / count;
        }

        private static double Mad(IReadOnlyList<double> values, double? median = null)
        {
            if (values == null || values.Count == 0) return double.NaN;
            double med = median ?? Median(values);
            var deviations = new double[values.Count];
            for (int i = 0; i < values.Count; i++) deviations[i] = Math.Abs(values[i] - med);
            return Median(deviations);
        }

        private static double MadScale(IReadOnlyList<double> values, double median, DataQualityOptions options)
        {
            var opt = options.Normalized();
            double mad = Mad(values, median);
            double raw = double.IsFinite(mad) ? mad * opt.MadScaleFactor : 0;
            double floor = Math.Max(1e-9, Math.Abs(median) * opt.MadRelativeFloor);
            return Math.Max(raw, floor);
        }

        private static double RollingStd(IReadOnlyList<double> values, int windowSize)
        {
            if (values == null || values.Count < 2) return 0;
            int w = Math.Max(2, windowSize);
            int start = Math.Max(0, values.Count - w);
            var buffer = new double[values.Count - start];
            for (int i = start; i < values.Count; i++) buffer[i - start] = values[i];
            return StdPct(buffer);
        }

        private static double StdPct(IReadOnlyList<double> values)
        {
            if (values == null || values.Count < 2) return 0;
            double mean = values.Average();
            double variance = values.Sum(v => (v - mean) * (v - mean)) / values.Count;
            double std = Math.Sqrt(variance);
            if (Math.Abs(mean) < 1e-9) return std <= 1e-9 ? 0 : 100.0;
            return std / Math.Abs(mean) * 100.0;
        }

        private static double Slope(IReadOnlyList<double> values)
        {
            var source = values ?? Array.Empty<double>();
            int n = source.Count;
            if (n < 2) return 0;
            double xMean = (n - 1) / 2.0;
            double yMean = source.Average();
            double numerator = 0, denominator = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = i - xMean;
                numerator += dx * (source[i] - yMean);
                denominator += dx * dx;
            }
            return denominator > 0 ? numerator / denominator : 0;
        }

        private static double SlopePct(IReadOnlyList<double> values)
        {
            if (values == null || values.Count < 2) return 0;
            double slope = Slope(values);
            double mean = values.Average();
            if (Math.Abs(mean) < 1e-9) return Math.Abs(slope) <= 1e-9 ? 0 : 100.0;
            return Math.Abs(slope) / Math.Abs(mean) * 100.0;
        }

        private static (int MaxRun, int StartIndex) LongestIdenticalRun(IReadOnlyList<double> values, double epsilon)
        {
            int n = values?.Count ?? 0;
            if (n == 0) return (0, 0);
            int bestRun = 1, bestStart = 0, run = 1, start = 0;
            for (int i = 1; i < n; i++)
            {
                if (double.IsFinite(values![i]) && double.IsFinite(values[i - 1])
                    && Math.Abs(values[i] - values[i - 1]) <= epsilon) run++;
                else { run = 1; start = i; }
                if (run > bestRun) { bestRun = run; bestStart = start; }
            }
            return (bestRun, bestStart);
        }

        private static string Reason(DataQualityIssueFlags flags, double? madScore)
        {
            if (flags == DataQualityIssueFlags.None) return string.Empty;
            var parts = new List<string>(4);
            if (flags.HasFlag(DataQualityIssueFlags.NonFinite)) parts.Add(DataQualityCodes.NonFinite);
            if (flags.HasFlag(DataQualityIssueFlags.Spike)) parts.Add(DataQualityCodes.Spike);
            if (flags.HasFlag(DataQualityIssueFlags.MadOutlier))
                parts.Add(madScore.HasValue
                    ? $"{DataQualityCodes.MadOutlier}(z={madScore.Value:0.##})"
                    : DataQualityCodes.MadOutlier);
            if (flags.HasFlag(DataQualityIssueFlags.TimestampDuplicate)) parts.Add(DataQualityCodes.TimestampDuplicate);
            if (flags.HasFlag(DataQualityIssueFlags.TimestampStale)) parts.Add(DataQualityCodes.TimestampStale);
            if (flags.HasFlag(DataQualityIssueFlags.TimestampOutOfOrder)) parts.Add(DataQualityCodes.TimestampOutOfOrder);
            if (flags.HasFlag(DataQualityIssueFlags.SensorFrozen)) parts.Add(DataQualityCodes.SensorFrozen);
            if (flags.HasFlag(DataQualityIssueFlags.RollingStdHigh)) parts.Add(DataQualityCodes.RollingStdHigh);
            if (flags.HasFlag(DataQualityIssueFlags.Drift)) parts.Add(DataQualityCodes.Drift);
            return string.Join(';', parts);
        }

        public static double StdPctForMonitor(IReadOnlyList<double> values) => StdPct(values);

        public static double SlopePctForMonitor(IReadOnlyList<double> values) => SlopePct(values);

        public static DataQualitySeriesResult ProcessSeries(
            DataQualitySeriesInput input, DataQualityOptions? options, string step, string stage)
        {
            ArgumentNullException.ThrowIfNull(input);
            var opt = (options ?? DataQualityOptions.Default).Normalized();
            var values = input.Values?.ToArray() ?? Array.Empty<double>();
            int n = values.Length;

            var sampleFlags = new DataQualityIssueFlags[n];
            var discarded = new bool[n];
            var madScores = new double?[n];
            var seriesFlags = DataQualityIssueFlags.None;
            var alarms = new List<DataQualityAlarm>();

            for (int i = 0; i < n; i++)
            {
                if (!double.IsFinite(values[i]))
                {
                    sampleFlags[i] |= DataQualityIssueFlags.NonFinite;
                    discarded[i] = true;
                }
            }

            double[] medianFiltered = MedianFilter(values, opt.MedianWindowSize);
            var reference = input.ReferenceValues?.Where(double.IsFinite).ToArray() ?? Array.Empty<double>();
            double finiteMedian = double.NaN;
            double madScale = 1e-9;
            if (reference.Length >= 3)
            {
                finiteMedian = Median(reference);
                madScale = MadScale(reference, finiteMedian, opt);
            }
            else
            {
                var finite = values.Where(double.IsFinite).ToArray();
                if (finite.Length > 0)
                {
                    finiteMedian = Median(finite);
                    madScale = MadScale(finite, finiteMedian, opt);
                }
            }

            for (int i = 0; i < n; i++)
            {
                if (!double.IsFinite(values[i])) continue;
                double score = Math.Abs(values[i] - finiteMedian) / madScale;
                madScores[i] = score;
                if (score > opt.MadThreshold) sampleFlags[i] |= DataQualityIssueFlags.MadOutlier;
                if (double.IsFinite(medianFiltered[i])
                    && Math.Abs(values[i] - medianFiltered[i]) > opt.MadThreshold * madScale)
                    sampleFlags[i] |= DataQualityIssueFlags.Spike;
            }

            if (input.Timestamps != null && input.Timestamps.Count == n)
            {
                for (int i = 1; i < n; i++)
                {
                    double deltaMs = (input.Timestamps[i] - input.Timestamps[i - 1]).TotalMilliseconds;
                    if (deltaMs < 0) { sampleFlags[i] |= DataQualityIssueFlags.TimestampOutOfOrder; discarded[i] = true; }
                    else if (deltaMs <= opt.TimestampDuplicateWindowMs) { sampleFlags[i] |= DataQualityIssueFlags.TimestampDuplicate; discarded[i] = true; }
                    else if (deltaMs > opt.TimestampStaleAfterMs) { sampleFlags[i] |= DataQualityIssueFlags.TimestampStale; discarded[i] = true; }
                }
            }

            bool timestampOrFiniteOnly = n > 0 && Enumerable.Range(0, n).All(i =>
                double.IsFinite(values[i])
                || (i > 0 && (sampleFlags[i] & (DataQualityIssueFlags.TimestampDuplicate
                    | DataQualityIssueFlags.TimestampStale | DataQualityIssueFlags.TimestampOutOfOrder)) != 0));
            var (maxIdenticalRun, identicalStart) = LongestIdenticalRun(values, opt.IdenticalEpsilon);
            bool frozen = n > 0 && timestampOrFiniteOnly && maxIdenticalRun >= opt.MaxConsecutiveIdentical;
            if (frozen)
            {
                for (int i = identicalStart; i < Math.Min(n, identicalStart + maxIdenticalRun); i++)
                    sampleFlags[i] |= DataQualityIssueFlags.SensorFrozen;
            }

            int outlierCount = 0;
            for (int i = 0; i < n; i++)
            {
                if ((sampleFlags[i] & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0)
                {
                    outlierCount++;
                    discarded[i] = true;
                }
                if (frozen && opt.InvalidateOnFrozenSensor && (sampleFlags[i] & DataQualityIssueFlags.SensorFrozen) != 0)
                    discarded[i] = true;
            }

            int maxConsecutiveOutliers = 0, consecutive = 0;
            for (int i = 0; i < n; i++)
            {
                if (discarded[i]) { consecutive++; maxConsecutiveOutliers = Math.Max(maxConsecutiveOutliers, consecutive); }
                else consecutive = 0;
            }
            bool consecutiveExceeded = maxConsecutiveOutliers >= opt.MaxConsecutiveOutliers;
            if (consecutiveExceeded) seriesFlags |= DataQualityIssueFlags.ConsecutiveOutliers;
            if (frozen) seriesFlags |= DataQualityIssueFlags.SensorFrozen;

            var accepted = new List<double>(n);
            for (int i = 0; i < n; i++)
                if (!discarded[i] && double.IsFinite(values[i])) accepted.Add(values[i]);
            double? rollingStdPct = null, slopePct = null;
            if (accepted.Count >= 2)
            {
                rollingStdPct = RollingStd(accepted, opt.RollingWindowSize);
                if (rollingStdPct > opt.RollingStdThresholdPct) seriesFlags |= DataQualityIssueFlags.RollingStdHigh;
            }
            if (accepted.Count >= 2)
            {
                slopePct = SlopePct(accepted);
                if (accepted.Count >= 3 && slopePct > opt.SlopeThresholdPctPerSample) seriesFlags |= DataQualityIssueFlags.Drift;
            }
            if (accepted.Count < opt.MinValidSamples) seriesFlags |= DataQualityIssueFlags.InsufficientValidSamples;
            for (int i = 0; i < n; i++) seriesFlags |= sampleFlags[i];

            bool validJudgement = true;
            string invalidReason = string.Empty;
            if (consecutiveExceeded)
            {
                validJudgement = false;
                invalidReason = $"{DataQualityCodes.ConsecutiveOutliers}({maxConsecutiveOutliers})";
            }
            if (accepted.Count < opt.MinValidSamples)
            {
                validJudgement = false;
                invalidReason = string.IsNullOrEmpty(invalidReason)
                    ? $"{DataQualityCodes.InsufficientValidSamples}({accepted.Count}<{opt.MinValidSamples})"
                    : $"{invalidReason};{DataQualityCodes.InsufficientValidSamples}";
            }
            if (frozen && opt.InvalidateOnFrozenSensor)
            {
                validJudgement = false;
                invalidReason = string.IsNullOrEmpty(invalidReason)
                    ? DataQualityCodes.SensorFrozen
                    : $"{invalidReason};{DataQualityCodes.SensorFrozen}";
            }

            var finiteAll = values.Where(double.IsFinite).ToArray();
            double rawMean = finiteAll.Length > 0 ? finiteAll.Average() : double.NaN;
            double processedMean = rawMean;
            switch (opt.FormalMethod)
            {
                case DataQualityMethod.None: processedMean = rawMean; break;
                case DataQualityMethod.Mean:
                case DataQualityMethod.MadFilteredMean: processedMean = accepted.Count > 0 ? accepted.Average() : double.NaN; break;
                case DataQualityMethod.Median: processedMean = accepted.Count > 0 ? Median(accepted) : double.NaN; break;
                case DataQualityMethod.TrimmedMean: processedMean = accepted.Count > 0 ? TrimmedMean(accepted, opt.TrimFraction) : double.NaN; break;
            }

            var samples = new DataQualitySampleAssessment[n];
            var processedValues = new double[n];
            for (int i = 0; i < n; i++)
            {
                double filtered = double.IsFinite(medianFiltered[i]) ? medianFiltered[i] : values[i];
                double processed = discarded[i] ? filtered : values[i];
                processedValues[i] = processed;
                string reason = Reason(sampleFlags[i], madScores[i]);
                bool isOutlier = (sampleFlags[i] & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0;
                samples[i] = new DataQualitySampleAssessment(
                    input.Signal, i + 1, values[i], processed,
                    double.IsFinite(medianFiltered[i]) ? medianFiltered[i] : null,
                    madScores[i], isOutlier, discarded[i], sampleFlags[i], reason);
            }

            return new DataQualitySeriesResult
            {
                Signal = input.Signal,
                Step = step,
                Stage = stage,
                Method = opt.FormalMethod.ToString(),
                SampleCount = n,
                AcceptedCount = accepted.Count,
                RejectedCount = n - accepted.Count,
                RawMean = rawMean,
                ProcessedMean = processedMean,
                Median = finiteAll.Length > 0 ? Median(finiteAll) : double.NaN,
                TrimmedMean = finiteAll.Length > 0 ? TrimmedMean(finiteAll, opt.TrimFraction) : double.NaN,
                MadScale = finiteAll.Length > 0 ? madScale : null,
                RollingStdPct = rollingStdPct,
                SlopePctPerSample = slopePct,
                MaxConsecutiveOutliers = maxConsecutiveOutliers,
                MaxConsecutiveIdentical = maxIdenticalRun,
                HasFrozenSensor = frozen,
                IsValidJudgement = validJudgement,
                InvalidReason = invalidReason,
                IssueFlags = seriesFlags == DataQualityIssueFlags.None ? string.Empty : seriesFlags.ToString(),
                Alarms = alarms,
                Samples = samples,
                AcceptedValues = accepted.ToArray(),
                ProcessedValues = processedValues
            };
        }
    }

    private sealed class LegacyStreamMonitor
    {
        private sealed class ChannelState
        {
            public List<double> Recent { get; } = new();
            public double? LastValue { get; set; }
            public DateTimeOffset? LastTimestamp { get; set; }
            public int IdenticalRun { get; set; }
            public bool FreezeAlarmed { get; set; }
            public bool StdAlarmed { get; set; }
            public bool DriftAlarmed { get; set; }
            public string? LastTimestampIssue { get; set; }
        }

        private readonly DataQualityOptions _options;
        private readonly string _step;
        private readonly string _stage;
        private readonly Dictionary<string, ChannelState> _channels = new(StringComparer.OrdinalIgnoreCase);

        public LegacyStreamMonitor(DataQualityOptions? options, string step, string stage)
        {
            _options = (options ?? DataQualityOptions.Default).Normalized();
            _step = step;
            _stage = stage;
        }

        public DataQualityObservation Observe(string signal, double value, DateTimeOffset timestamp, long elapsedMs = 0)
        {
            if (!_channels.TryGetValue(signal, out var ch))
            {
                ch = new ChannelState();
                _channels[signal] = ch;
            }
            var issues = DataQualityIssueFlags.None;
            var alarms = new List<DataQualityAlarm>();
            int sequence = ch.Recent.Count + 1;

            if (!double.IsFinite(value))
            {
                issues |= DataQualityIssueFlags.NonFinite;
                alarms.Add(new DataQualityAlarm(
                    DataQualityCodes.NonFinite, signal, _step, _stage,
                    DataQualityCodes.SeverityWarning,
                    $"Non-finite sample value in {signal}.", "NaN/Infinity", sequence));
            }
            if (ch.LastTimestamp.HasValue)
            {
                double deltaMs = (timestamp - ch.LastTimestamp.Value).TotalMilliseconds;
                string? code = null;
                if (deltaMs < 0) { issues |= DataQualityIssueFlags.TimestampOutOfOrder; code = DataQualityCodes.TimestampOutOfOrder; }
                else if (deltaMs <= _options.TimestampDuplicateWindowMs) { issues |= DataQualityIssueFlags.TimestampDuplicate; code = DataQualityCodes.TimestampDuplicate; }
                else if (deltaMs > _options.TimestampStaleAfterMs) { issues |= DataQualityIssueFlags.TimestampStale; code = DataQualityCodes.TimestampStale; }
                if (code != null && !string.Equals(ch.LastTimestampIssue, code, StringComparison.Ordinal))
                {
                    alarms.Add(new DataQualityAlarm(
                        code, signal, _step, _stage, DataQualityCodes.SeverityWarning,
                        $"{code} detected in {signal} (delta={deltaMs:0} ms).",
                        $"deltaMs={deltaMs:0}", sequence));
                }
                ch.LastTimestampIssue = code;
            }
            ch.LastTimestamp = timestamp;

            if (ch.LastValue.HasValue && double.IsFinite(value)
                && Math.Abs(value - ch.LastValue.Value) <= _options.IdenticalEpsilon) ch.IdenticalRun++;
            else { ch.IdenticalRun = 1; ch.FreezeAlarmed = false; }
            ch.LastValue = value;

            if (double.IsFinite(value))
            {
                ch.Recent.Add(value);
                int keep = Math.Max(_options.RollingWindowSize * 4, 50);
                if (ch.Recent.Count > keep) ch.Recent.RemoveRange(0, ch.Recent.Count - keep);
            }

            if (ch.IdenticalRun >= _options.MaxConsecutiveIdentical)
            {
                issues |= DataQualityIssueFlags.SensorFrozen;
                if (!ch.FreezeAlarmed)
                {
                    ch.FreezeAlarmed = true;
                    alarms.Add(new DataQualityAlarm(
                        DataQualityCodes.SensorFrozen, signal, _step, _stage,
                        DataQualityCodes.SeverityCritical,
                        $"Sensor frozen: {signal} repeated {ch.IdenticalRun} identical samples.",
                        $"identicalRun={ch.IdenticalRun}, threshold={_options.MaxConsecutiveIdentical}", sequence));
                }
            }

            double? rollingStdPct = null;
            if (ch.Recent.Count >= _options.RollingWindowSize)
            {
                var window = ch.Recent.Skip(ch.Recent.Count - _options.RollingWindowSize).ToArray();
                rollingStdPct = LegacyDataQuality.StdPctForMonitor(window);
                if (rollingStdPct > _options.RollingStdThresholdPct)
                {
                    issues |= DataQualityIssueFlags.RollingStdHigh;
                    if (!ch.StdAlarmed)
                    {
                        ch.StdAlarmed = true;
                        alarms.Add(new DataQualityAlarm(
                            DataQualityCodes.RollingStdHigh, signal, _step, _stage,
                            DataQualityCodes.SeverityWarning,
                            $"Rolling standard deviation {rollingStdPct:0.###}% exceeds threshold in {signal}.",
                            $"rollingStdPct={rollingStdPct:0.###}, window={_options.RollingWindowSize}", sequence));
                    }
                }
                else ch.StdAlarmed = false;
            }

            double? slopePct = null;
            if (ch.Recent.Count >= Math.Max(3, _options.RollingWindowSize))
            {
                var window = ch.Recent.Skip(ch.Recent.Count - Math.Max(3, _options.RollingWindowSize)).ToArray();
                slopePct = LegacyDataQuality.SlopePctForMonitor(window);
                if (slopePct > _options.SlopeThresholdPctPerSample)
                {
                    issues |= DataQualityIssueFlags.Drift;
                    if (!ch.DriftAlarmed)
                    {
                        ch.DriftAlarmed = true;
                        alarms.Add(new DataQualityAlarm(
                            DataQualityCodes.Drift, signal, _step, _stage,
                            DataQualityCodes.SeverityWarning,
                            $"Linear drift {slopePct:0.###}%/sample exceeds threshold in {signal}.",
                            $"slopePctPerSample={slopePct:0.###}", sequence));
                    }
                }
                else ch.DriftAlarmed = false;
            }

            return new DataQualityObservation(signal, sequence, value, issues, ch.IdenticalRun,
                rollingStdPct, slopePct, alarms);
        }
    }

}
