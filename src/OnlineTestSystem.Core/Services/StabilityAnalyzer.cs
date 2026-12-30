using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 滑动窗口稳定性分析器：对电压、电流、输入功率、真空度、流量、吸入效率做窗口统计，
/// 只有窗口内全部指标满足阈值才判为稳定。是否连续稳定由调用方按窗口计数。
/// </summary>
public sealed class StabilityAnalyzer
{
    private readonly Queue<StabilitySample> _window = new();
    private readonly StabilityOptions _options;
    private readonly double? _referenceVoltage;
    private double? _previousEfficiencyMean;

    public StabilityAnalyzer(StabilityOptions options, double? referenceVoltage = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (_options.WindowSize < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "WindowSize must be at least 1.");
        _referenceVoltage = referenceVoltage;
    }

    public StabilityOptions Options => _options;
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

    /// <summary>
    /// 评估当前滑动窗口。窗口未满时返回 false（evaluation 为不稳定占位）；
    /// 窗口已满时返回 true，并给出是否稳定及失败指标。
    /// </summary>
    public bool TryEvaluate(out StabilityEvaluation evaluation)
    {
        if (_window.Count < _options.WindowSize)
        {
            evaluation = new StabilityEvaluation(
                IsStable: false,
                Metrics: new StabilityMetrics(0, 0, 0, 0, 0, 0, 0, 0, 0),
                FailedMetrics: Array.Empty<string>());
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
                IsStable: false,
                Metrics: new StabilityMetrics(
                    double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                    double.NaN, double.NaN, double.NaN, double.NaN),
                FailedMetrics: new[] { "NonFinite" });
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
        double voltageRangePct = RelativeRangePct(voltages, voltageMean);
        double voltageDeviationPct = _referenceVoltage is > 0 && double.IsFinite(_referenceVoltage.Value)
            ? Math.Abs(voltageMean - _referenceVoltage.Value) / _referenceVoltage.Value * 100.0
            : 0;
        if (voltageRangePct > _options.VoltageFluctuationPct) failed.Add("VoltageRange");
        if (voltageDeviationPct > _options.VoltageFluctuationPct) failed.Add("VoltageDeviation");

        double currentMean = Mean(currents);
        double currentStdPct = RelativeStdPct(currents, currentMean);
        double currentSlopePct = RelativeSlopePct(currents, currentMean);
        if (currentStdPct > _options.CurrentStdPct) failed.Add("CurrentStd");
        if (currentSlopePct > _options.CurrentSlopePct) failed.Add("CurrentSlope");

        double powerMean = Mean(powers);
        double powerCvPct = RelativeStdPct(powers, powerMean);
        if (powerCvPct > _options.PowerFluctuationPct) failed.Add("PowerCv");

        double vacuumMean = Mean(vacuums);
        double vacuumRangePct = RelativeRangePct(vacuums, vacuumMean);
        double vacuumStdPct = RelativeStdPct(vacuums, vacuumMean);
        if (vacuumRangePct > _options.VacuumFluctuationPct) failed.Add("VacuumRange");
        if (vacuumStdPct > _options.VacuumFluctuationPct) failed.Add("VacuumStd");

        double flowMean = Mean(flows);
        double flowSlopePct = RelativeSlopePct(flows, flowMean);
        if (flowSlopePct > _options.FlowSlopePct) failed.Add("FlowSlope");

        double efficiencyMean = Mean(efficiencies);
        double efficiencyWithinPct = RelativeStdPct(efficiencies, efficiencyMean);
        double efficiencyWindowShiftPct = _previousEfficiencyMean is > 0
                                          && double.IsFinite(_previousEfficiencyMean.Value)
                                          && efficiencyMean > 0
            ? Math.Abs(efficiencyMean - _previousEfficiencyMean.Value) / _previousEfficiencyMean.Value * 100.0
            : 0;
        double efficiencyConsistencyPct = Math.Max(efficiencyWithinPct, efficiencyWindowShiftPct);
        if (efficiencyConsistencyPct > _options.EfficiencyConsistencyPct) failed.Add("EfficiencyConsistency");
        _previousEfficiencyMean = efficiencyMean;

        var metrics = new StabilityMetrics(
            voltageRangePct,
            voltageDeviationPct,
            currentStdPct,
            currentSlopePct,
            powerCvPct,
            vacuumRangePct,
            vacuumStdPct,
            flowSlopePct,
            efficiencyConsistencyPct);
        evaluation = new StabilityEvaluation(failed.Count == 0, metrics, failed);
        return true;
    }

    private static double Mean(double[] values)
        => values.Length == 0 ? 0 : values.Average();

    private static double RelativeRangePct(double[] values, double mean)
    {
        double range = values.Max() - values.Min();
        if (Math.Abs(mean) < 1e-9)
            return range <= 1e-9 ? 0 : 100.0;
        return range / Math.Abs(mean) * 100.0;
    }

    private static double RelativeStdPct(double[] values, double mean)
    {
        double variance = values.Sum(v => (v - mean) * (v - mean)) / values.Length;
        double std = Math.Sqrt(variance);
        if (Math.Abs(mean) < 1e-9)
            return std <= 1e-9 ? 0 : 100.0;
        return std / Math.Abs(mean) * 100.0;
    }

    /// <summary>最小二乘斜率（按样本序号）相对均值的百分比变化，用于判断缓慢漂移。</summary>
    private static double RelativeSlopePct(double[] values, double mean)
    {
        int n = values.Length;
        if (n < 2) return 0;

        double xMean = (n - 1) / 2.0;
        double numerator = 0;
        double denominator = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = i - xMean;
            numerator += dx * (values[i] - mean);
            denominator += dx * dx;
        }
        double slope = denominator > 0 ? numerator / denominator : 0;
        if (Math.Abs(mean) < 1e-9)
            return Math.Abs(slope) <= 1e-9 ? 0 : 100.0;
        return Math.Abs(slope) / Math.Abs(mean) * 100.0;
    }
}
