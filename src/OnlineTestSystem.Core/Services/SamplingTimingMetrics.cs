namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 一次采样拍的调度结果。
/// <see cref="SampledAt"/> 与 <see cref="MonotonicTimestamp"/> 均对应「本拍开始」而非读完仪表之后，
/// 因此同一拍内三路串口的读数共享同一个采样时间戳。
/// </summary>
/// <param name="Index">从 0 开始的采样序号。</param>
/// <param name="MonotonicTimestamp">单调时钟上的起点（TimeProvider.GetTimestamp）。</param>
/// <param name="SampledAt">对应的墙钟采样时间戳。</param>
/// <param name="ElapsedSinceStartMs">相对调度器起点的单调耗时（ms）。</param>
/// <param name="IntervalMs">与上一拍的单调间隔（ms）；首拍为 0。</param>
/// <param name="DeviationMs">相对目标周期的偏差（ms）；首拍为 0。</param>
/// <param name="Overrun">是否超过目标周期 + 超限容差。</param>
public readonly record struct SamplingTick(
    int Index,
    long MonotonicTimestamp,
    DateTimeOffset SampledAt,
    double ElapsedSinceStartMs,
    double IntervalMs,
    double DeviationMs,
    bool Overrun);

/// <summary>采样周期统计快照（不可变），用于现场诊断与验收核对。</summary>
/// <param name="IntervalMs">目标采样起始间隔（ms）。</param>
/// <param name="SampleCount">已发放的采样拍数。</param>
/// <param name="OverrunCount">超过「目标周期 + 超限容差」的间隔次数。</param>
/// <param name="MeanIntervalMs">实际间隔均值（ms）。</param>
/// <param name="MaxIntervalMs">实际间隔最大值（ms）。</param>
/// <param name="P95IntervalMs">实际间隔 P95（ms，最近秩法）。</param>
/// <param name="P95DeviationMs">绝对偏差 P95（ms，最近秩法）。</param>
/// <param name="IntervalsMs">逐拍实际间隔（ms），首拍不计入。</param>
public sealed record SamplingTimingMetrics(
    int IntervalMs,
    int SampleCount,
    int OverrunCount,
    double MeanIntervalMs,
    double MaxIntervalMs,
    double P95IntervalMs,
    double P95DeviationMs,
    IReadOnlyList<double> IntervalsMs)
{
    public static SamplingTimingMetrics Empty(int intervalMs)
        => new(intervalMs, 0, 0, 0, 0, 0, 0, Array.Empty<double>());

    public string FormatSummary()
        => $"target={IntervalMs}ms samples={SampleCount} overrun={OverrunCount} " +
           $"mean={MeanIntervalMs:0.0}ms p95={P95IntervalMs:0.0}ms p95Dev={P95DeviationMs:0.0}ms";
}

/// <summary>累积实际采样间隔并生成统计快照；时间源由调度器统一提供（单调时钟）。</summary>
internal sealed class SamplingTimingAccumulator
{
    private readonly int _intervalMs;
    private readonly double _overrunToleranceMs;
    private readonly List<double> _intervalsMs = new();
    private int _overrunCount;

    public SamplingTimingAccumulator(int intervalMs, double overrunToleranceMs)
    {
        _intervalMs = intervalMs;
        _overrunToleranceMs = overrunToleranceMs;
    }

    /// <summary>记录一拍实际间隔，返回是否构成周期超限。</summary>
    public bool Record(double intervalMs)
    {
        _intervalsMs.Add(intervalMs);
        bool overrun = intervalMs > _intervalMs + _overrunToleranceMs;
        if (overrun) _overrunCount++;
        return overrun;
    }

    public SamplingTimingMetrics Snapshot()
    {
        if (_intervalsMs.Count == 0) return SamplingTimingMetrics.Empty(_intervalMs);

        double mean = 0;
        double max = 0;
        var deviations = new double[_intervalsMs.Count];
        for (int i = 0; i < _intervalsMs.Count; i++)
        {
            double value = _intervalsMs[i];
            mean += value;
            if (value > max) max = value;
            deviations[i] = Math.Abs(value - _intervalMs);
        }

        mean /= _intervalsMs.Count;
        var sortedIntervals = _intervalsMs.OrderBy(x => x).ToArray();
        Array.Sort(deviations);
        int p95Index = Percentile95Index(sortedIntervals.Length);

        return new SamplingTimingMetrics(
            _intervalMs,
            _intervalsMs.Count + 1, // 首拍无间隔
            _overrunCount,
            mean,
            max,
            sortedIntervals[p95Index],
            deviations[p95Index],
            _intervalsMs.ToArray());
    }

    private static int Percentile95Index(int count)
        => Math.Clamp((int)Math.Ceiling(count * 0.95) - 1, 0, Math.Max(0, count - 1));
}
