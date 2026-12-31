using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 滑动窗口稳定性分析器：对电压、电流、输入功率、真空度、流量、吸入效率做窗口统计，
/// 只有窗口内全部指标满足阈值才判为稳定。是否连续稳定由调用方按窗口计数。
/// <para>
/// 使用固定容量环形缓冲区保存样本，并为六个指标各预分配一个窗口大小的数组；
/// 每次评估只按窗口顺序填充数组，不再创建临时样本数组/指标数组，
/// 统计公式与计算顺序保持原样，避免浮点计算差异影响判定。
/// </para>
/// </summary>
public sealed class StabilityAnalyzer
{
    private readonly StabilitySample[] _buffer;
    private readonly StabilityOptions _options;
    private readonly double? _referenceVoltage;
    private readonly double[] _voltages;
    private readonly double[] _currents;
    private readonly double[] _powers;
    private readonly double[] _vacuums;
    private readonly double[] _flows;
    private readonly double[] _efficiencies;
    private double? _previousEfficiencyMean;
    private int _writeIndex;
    private int _count;

    public StabilityAnalyzer(StabilityOptions options, double? referenceVoltage = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (_options.WindowSize < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "WindowSize must be at least 1.");

        _referenceVoltage = referenceVoltage;
        int windowSize = _options.WindowSize;
        _buffer = new StabilitySample[windowSize];
        _voltages = new double[windowSize];
        _currents = new double[windowSize];
        _powers = new double[windowSize];
        _vacuums = new double[windowSize];
        _flows = new double[windowSize];
        _efficiencies = new double[windowSize];
    }

    public StabilityOptions Options => _options;
    public int SampleCount { get; private set; }
    public int WindowCount => _count;
    public bool HasFullWindow => _count >= _options.WindowSize;

    public void Reset()
    {
        _writeIndex = 0;
        _count = 0;
        _previousEfficiencyMean = null;
        SampleCount = 0;
    }

    public void AddSample(StabilitySample sample)
    {
        _buffer[_writeIndex] = sample;
        _writeIndex++;
        if (_writeIndex >= _buffer.Length) _writeIndex = 0;
        if (_count < _buffer.Length) _count++;
        SampleCount++;
    }

    /// <summary>
    /// 评估当前滑动窗口。窗口未满时返回 false（evaluation 为不稳定占位）；
    /// 窗口已满时返回 true，并给出是否稳定及失败指标。
    /// </summary>
    public bool TryEvaluate(out StabilityEvaluation evaluation)
    {
        if (_count < _options.WindowSize)
        {
            evaluation = new StabilityEvaluation(
                IsStable: false,
                Metrics: new StabilityMetrics(0, 0, 0, 0, 0, 0, 0, 0, 0),
                FailedMetrics: Array.Empty<string>());
            return false;
        }

        // 环形缓冲区的逻辑起点：未写满时从 0 开始，写满后从下一次要覆盖的位置（最旧样本）开始。
        int start = _count == _buffer.Length ? _writeIndex : 0;
        bool allFinite = true;
        for (int i = 0; i < _buffer.Length; i++)
        {
            StabilitySample sample = _buffer[(start + i) % _buffer.Length];
            if (!double.IsFinite(sample.Voltage) || !double.IsFinite(sample.Current)
                || !double.IsFinite(sample.Power) || !double.IsFinite(sample.VacuumKpa)
                || !double.IsFinite(sample.FlowLs) || !double.IsFinite(sample.InletEfficiencyPct))
            {
                allFinite = false;
                break;
            }
            _voltages[i] = sample.Voltage;
            _currents[i] = sample.Current;
            _powers[i] = sample.Power;
            _vacuums[i] = sample.VacuumKpa;
            _flows[i] = sample.FlowLs;
            _efficiencies[i] = sample.InletEfficiencyPct;
        }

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

        List<string>? failed = null;

        double voltageMean = Mean(_voltages);
        double voltageRangePct = RelativeRangePct(_voltages, voltageMean);
        double voltageDeviationPct = _referenceVoltage is > 0 && double.IsFinite(_referenceVoltage.Value)
            ? Math.Abs(voltageMean - _referenceVoltage.Value) / _referenceVoltage.Value * 100.0
            : 0;
        if (voltageRangePct > _options.VoltageFluctuationPct)
            (failed ??= new List<string>(4)).Add("VoltageRange");
        if (voltageDeviationPct > _options.VoltageFluctuationPct)
            (failed ??= new List<string>(4)).Add("VoltageDeviation");

        double currentMean = Mean(_currents);
        double currentStdPct = RelativeStdPct(_currents, currentMean);
        double currentSlopePct = RelativeSlopePct(_currents, currentMean);
        if (currentStdPct > _options.CurrentStdPct)
            (failed ??= new List<string>(4)).Add("CurrentStd");
        if (currentSlopePct > _options.CurrentSlopePct)
            (failed ??= new List<string>(4)).Add("CurrentSlope");

        double powerMean = Mean(_powers);
        double powerCvPct = RelativeStdPct(_powers, powerMean);
        if (powerCvPct > _options.PowerFluctuationPct)
            (failed ??= new List<string>(4)).Add("PowerCv");

        double vacuumMean = Mean(_vacuums);
        double vacuumRangePct = RelativeRangePct(_vacuums, vacuumMean);
        double vacuumStdPct = RelativeStdPct(_vacuums, vacuumMean);
        if (vacuumRangePct > _options.VacuumFluctuationPct)
            (failed ??= new List<string>(4)).Add("VacuumRange");
        if (vacuumStdPct > _options.VacuumFluctuationPct)
            (failed ??= new List<string>(4)).Add("VacuumStd");

        double flowMean = Mean(_flows);
        double flowSlopePct = RelativeSlopePct(_flows, flowMean);
        if (flowSlopePct > _options.FlowSlopePct)
            (failed ??= new List<string>(4)).Add("FlowSlope");

        double efficiencyMean = Mean(_efficiencies);
        double efficiencyWithinPct = RelativeStdPct(_efficiencies, efficiencyMean);
        double efficiencyWindowShiftPct = _previousEfficiencyMean is > 0
                                          && double.IsFinite(_previousEfficiencyMean.Value)
                                          && efficiencyMean > 0
            ? Math.Abs(efficiencyMean - _previousEfficiencyMean.Value) / _previousEfficiencyMean.Value * 100.0
            : 0;
        double efficiencyConsistencyPct = Math.Max(efficiencyWithinPct, efficiencyWindowShiftPct);
        if (efficiencyConsistencyPct > _options.EfficiencyConsistencyPct)
            (failed ??= new List<string>(4)).Add("EfficiencyConsistency");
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
        IReadOnlyList<string> failedMetrics = failed ?? (IReadOnlyList<string>)Array.Empty<string>();
        evaluation = new StabilityEvaluation(failed == null || failed.Count == 0, metrics, failedMetrics);
        return true;
    }

    private static double Mean(double[] values)
    {
        int n = values.Length;
        if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += values[i];
        return sum / n;
    }

    private static double RelativeRangePct(double[] values, double mean)
    {
        int n = values.Length;
        if (n == 0) return 0;
        double min = values[0];
        double max = values[0];
        for (int i = 1; i < n; i++)
        {
            double v = values[i];
            if (v > max) max = v;
            if (v < min) min = v;
        }
        double range = max - min;
        if (Math.Abs(mean) < 1e-9)
            return range <= 1e-9 ? 0 : 100.0;
        return range / Math.Abs(mean) * 100.0;
    }

    private static double RelativeStdPct(double[] values, double mean)
    {
        int n = values.Length;
        if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double d = values[i] - mean;
            sum += d * d;
        }
        double variance = sum / n;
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
