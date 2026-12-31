namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 统一的采样周期调度器：把间隔按「采样起始间隔」解释，只等待目标周期减去已耗时的剩余时间，
/// 使实际节拍 = max(目标周期, 通信 + 计算耗时)，而不再是「目标周期 + 通信 + 计算」。
///
/// 约束：
/// 1. 单调时钟计时（<see cref="TimeProvider.GetTimestamp"/>），不受系统时间跳变影响；
/// 2. 单拍超时后重锚定到当前时刻，禁止连续追赶采样；
/// 3. 通过 <see cref="MarkTickCompleted"/> 租约保证上一拍（含串口通信与计算）结束后才允许进入下一拍；
/// 4. 若工艺要求「仪表应答后必须保持静默时间」，可将 <paramref name="minPostReadGuardMs"/> 设为该值，
///    此时下一拍起始 = max(上一拍起点 + intervalMs, 上一拍完成 + minPostReadGuardMs)，
///    不会错误地扣掉这段必需的等待。
/// </summary>
public sealed class SamplingScheduler
{
    /// <summary>默认超限容差（ms）：覆盖 Windows 定时器粒度（约 15.6ms），与 P95 验收阈值一致。</summary>
    public const int DefaultOverrunToleranceMs = 20;

    /// <summary>
    /// 异步等待末尾的单调自旋窗口（ms）。Windows 默认定时器粒度约 15.6ms，
    /// 仅用 Task.Delay 会产生一个粒度的单侧超调；最后 15ms 自旋收尾可把 P95 偏差压到 20ms 内。
    /// </summary>
    private const double PrecisionSpinWindowMs = 15.0;

    private readonly double _intervalMs;
    private readonly long _intervalTicks;
    private readonly double _minPostReadGuardMs;
    private readonly long _guardTicks;
    private readonly TimeProvider _timeProvider;
    private readonly bool _usePrecisionSpin;
    private readonly SamplingTimingAccumulator _accumulator;

    private readonly long _originTimestamp;
    private long _nextAnchorTimestamp;
    private long _lastTickTimestamp;
    private long _lastCompletionTimestamp;
    private int _tickIndex = -1;
    private int _tickLease; // 0 = 空闲；1 = 当前拍尚未 MarkTickCompleted

    public SamplingScheduler(
        int intervalMs,
        double minPostReadGuardMs = 0,
        double overrunToleranceMs = DefaultOverrunToleranceMs,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(intervalMs, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(minPostReadGuardMs);
        ArgumentOutOfRangeException.ThrowIfNegative(overrunToleranceMs);

        _timeProvider = timeProvider ?? TimeProvider.System;
        // 虚拟时钟测试不能自旋（时间不会自行推进）；仅系统时钟启用精确收尾。
        _usePrecisionSpin = ReferenceEquals(_timeProvider, TimeProvider.System);
        double frequency = _timeProvider.TimestampFrequency;
        if (!double.IsFinite(frequency) || frequency <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeProvider), "TimestampFrequency must be positive.");

        _intervalMs = intervalMs;
        _intervalTicks = ToTicks(intervalMs, frequency);
        _minPostReadGuardMs = minPostReadGuardMs;
        _guardTicks = ToTicks(minPostReadGuardMs, frequency);
        _accumulator = new SamplingTimingAccumulator(intervalMs, overrunToleranceMs);

        _originTimestamp = _timeProvider.GetTimestamp();
        _nextAnchorTimestamp = _originTimestamp;
        _lastTickTimestamp = _originTimestamp;
        _lastCompletionTimestamp = _originTimestamp;
    }

    public int IntervalMs => (int)_intervalMs;
    public double MinPostReadGuardMs => _minPostReadGuardMs;
    public SamplingTimingMetrics Metrics => _accumulator.Snapshot();

    /// <summary>
    /// 等待到下一拍起始时刻并返回该拍的实际时间戳；首拍立即返回。
    /// </summary>
    /// <param name="ct">取消令牌；取消时释放租约并原样抛出。</param>
    /// <param name="maxDelayMs">可选等待上限（如自适应等待的最大剩余时间），防止越过阶段截止时刻。</param>
    public async ValueTask<SamplingTick> WaitForNextTickAsync(
        CancellationToken ct = default, double? maxDelayMs = null)
    {
        ct.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _tickLease, 1, 0) != 0)
            throw new InvalidOperationException(
                "Previous sampling tick is still in progress; call MarkTickCompleted() before waiting for the next tick.");

        try
        {
            long now = _timeProvider.GetTimestamp();
            double frequency = _timeProvider.TimestampFrequency;

            long target = _nextAnchorTimestamp;
            // 已错过目标锚点：重锚定到当前时刻，绝不补采错过的拍。
            if (target < now) target = now;
            if (_tickIndex >= 0 && _guardTicks > 0)
            {
                long guarded = _lastCompletionTimestamp + _guardTicks;
                if (target < guarded) target = guarded;
            }

            if (maxDelayMs.HasValue)
            {
                long capTarget = now + ToTicks(Math.Max(0, maxDelayMs.Value), frequency);
                if (target > capTarget) target = capTarget;
            }

            double delayMs = ToMilliseconds(target - now, frequency);
            if (delayMs > 0)
            {
                double asyncPart = _usePrecisionSpin ? delayMs - PrecisionSpinWindowMs : delayMs;
                if (asyncPart > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(asyncPart), _timeProvider, ct).ConfigureAwait(false);
                if (target > _timeProvider.GetTimestamp())
                    SpinUntil(target, ct);
            }

            long actual = _timeProvider.GetTimestamp();
            double intervalMs = _tickIndex < 0
                ? 0
                : ToMilliseconds(actual - _lastTickTimestamp, frequency);
            bool overrun = _tickIndex >= 0 && _accumulator.Record(intervalMs);

            _tickIndex++;
            _lastTickTimestamp = actual;
            // 下一拍锚点基于本拍实际起点；超时后整体顺延，不追赶。
            _nextAnchorTimestamp = actual + _intervalTicks;

            return new SamplingTick(
                _tickIndex,
                actual,
                _timeProvider.GetUtcNow(),
                ToMilliseconds(actual - _originTimestamp, frequency),
                intervalMs,
                _tickIndex == 0 ? 0 : intervalMs - _intervalMs,
                overrun);
        }
        catch
        {
            Volatile.Write(ref _tickLease, 0);
            throw;
        }
    }

    /// <summary>标记本拍采集与计算已完成；必须在下一拍 <see cref="WaitForNextTickAsync"/> 之前调用。</summary>
    public void MarkTickCompleted()
    {
        _lastCompletionTimestamp = _timeProvider.GetTimestamp();
        Volatile.Write(ref _tickLease, 0);
    }

    private void SpinUntil(long target, CancellationToken ct)
    {
        // Task.Delay 可能提前数毫秒返回；用单调时钟自旋补齐最后一段，避免定时器粒度引入的单侧超调。
        while (_timeProvider.GetTimestamp() < target)
        {
            ct.ThrowIfCancellationRequested();
            Thread.SpinWait(32);
        }
    }

    private static long ToTicks(double milliseconds, double frequency)
        => (long)Math.Round(milliseconds * frequency / 1000.0);

    private static double ToMilliseconds(long ticks, double frequency)
        => ticks * 1000.0 / frequency;
}
