using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 采样周期调度器：验证起始间隔补偿、超时不追赶、禁止重叠、取消、应答后静默保护与统计指标。
/// 使用虚拟 TimeProvider，避免依赖 Windows 15.6ms 定时器抖动。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class SamplingSchedulerTests
{
    [Fact]
    public async Task NormalCadence_CompensatesCommunicationAndComputation()
    {
        var clock = new VirtualTimeProvider();
        var scheduler = new SamplingScheduler(200, timeProvider: clock);
        var startTimes = new List<double>();

        for (int i = 0; i < 10; i++)
        {
            var pending = scheduler.WaitForNextTickAsync().AsTask();
            if (i > 0) clock.AdvanceBy(150); // 补满 200ms 起始间隔的剩余时间
            var tick = await pending.WaitAsync(TimeSpan.FromSeconds(2));
            startTimes.Add(tick.ElapsedSinceStartMs);
            scheduler.MarkTickCompleted();
            // 模拟三路并读 + 计算共 50ms。
            clock.AdvanceBy(50);
        }

        Assert.Equal(10, startTimes.Count);
        for (int i = 0; i < 10; i++) Assert.Equal(i * 200.0, startTimes[i], 6);
        var metrics = scheduler.Metrics;
        Assert.Equal(10, metrics.SampleCount);
        Assert.Equal(0, metrics.OverrunCount);
        Assert.Equal(200, metrics.P95IntervalMs, 6);
        Assert.Equal(0, metrics.P95DeviationMs, 6);
        // 10 拍、单次 50ms：旧方式 200*9 + 50*10 = 2300ms，补偿后 200*9 + 50 = 1850ms。
        Assert.Equal(1850, clock.ElapsedMs);
    }

    [Fact]
    public async Task SlowRead_ReanchorsWithoutCatchUpAndCountsOverrun()
    {
        var clock = new VirtualTimeProvider();
        var scheduler = new SamplingScheduler(200, timeProvider: clock);
        var startTimes = new List<double>();

        for (int i = 0; i < 4; i++)
        {
            var tick = await scheduler.WaitForNextTickAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            startTimes.Add(tick.ElapsedSinceStartMs);
            scheduler.MarkTickCompleted();
            clock.AdvanceBy(250); // 单次读取超出 200ms 目标周期
        }

        // 每个错过的截止点都被跳过，不存在连发追赶。
        Assert.Equal(4, startTimes.Count);
        for (int i = 0; i < 4; i++) Assert.Equal(i * 250.0, startTimes[i], 6);
        var metrics = scheduler.Metrics;
        Assert.Equal(4, metrics.SampleCount);
        Assert.Equal(3, metrics.OverrunCount);
        Assert.Equal(250, metrics.P95IntervalMs, 6);
        Assert.Equal(50, metrics.P95DeviationMs, 6);
    }

    [Fact]
    public async Task OverlappingTick_IsRejectedUntilPreviousCompleted()
    {
        var clock = new VirtualTimeProvider();
        var scheduler = new SamplingScheduler(200, timeProvider: clock);

        var first = await scheduler.WaitForNextTickAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, first.Index);
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await scheduler.WaitForNextTickAsync());

        scheduler.MarkTickCompleted();
        var pending = scheduler.WaitForNextTickAsync().AsTask();
        clock.AdvanceBy(200);
        var second = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, second.Index);
        Assert.Equal(200, second.IntervalMs, 6);
        scheduler.MarkTickCompleted();
    }

    [Fact]
    public async Task Cancellation_PropagatesAndReleasesLease()
    {
        var clock = new VirtualTimeProvider();
        var scheduler = new SamplingScheduler(200, timeProvider: clock);
        using var cts = new CancellationTokenSource();

        // 首拍立即返回；在第二拍等待期间取消。
        var first = await scheduler.WaitForNextTickAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, first.Index);
        scheduler.MarkTickCompleted();

        var pending = scheduler.WaitForNextTickAsync(cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        var pendingNext = scheduler.WaitForNextTickAsync().AsTask();
        clock.AdvanceBy(200);
        var next = await pendingNext.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, next.Index);
        scheduler.MarkTickCompleted();
    }

    [Fact]
    public async Task PostReadGuard_PreservesMandatoryHoldAfterReply()
    {
        var clock = new VirtualTimeProvider();
        // 工艺要求应答后至少静默 60ms：200ms 起始间隔不能被扣到 60ms 以下。
        var scheduler = new SamplingScheduler(200, minPostReadGuardMs: 60, timeProvider: clock);
        var startTimes = new List<double>();

        for (int i = 0; i < 3; i++)
        {
            var pending = scheduler.WaitForNextTickAsync().AsTask();
            if (i > 0) clock.AdvanceBy(60); // 180ms 完成 + 60ms 静默 = 240ms 后进入下一拍
            var tick = await pending.WaitAsync(TimeSpan.FromSeconds(2));
            startTimes.Add(tick.ElapsedSinceStartMs);
            clock.AdvanceBy(180); // 通信 + 计算耗时接近目标周期
            scheduler.MarkTickCompleted();
        }

        // 第 1 拍起点 0，完成 180 + 静默 60 = 240 > 200 → 下一拍在 240 开始。
        Assert.Equal(3, startTimes.Count);
        for (int i = 0; i < 3; i++) Assert.Equal(i * 240.0, startTimes[i], 6);
    }

    [Fact]
    public async Task MaxDelayCap_DoesNotWaitPastDeadline()
    {
        var clock = new VirtualTimeProvider();
        var scheduler = new SamplingScheduler(200, timeProvider: clock);

        await scheduler.WaitForNextTickAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        scheduler.MarkTickCompleted();
        var pending = scheduler.WaitForNextTickAsync(maxDelayMs: 120).AsTask();
        clock.AdvanceBy(120);
        var tick = await pending.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(120, tick.ElapsedSinceStartMs, 6);
        Assert.Equal(120, tick.IntervalMs, 6);
        scheduler.MarkTickCompleted();
    }

    [Fact]
    public async Task RecordedTimestamps_ReplayDataQualityJudgementIsStable()
    {
        var clock = new VirtualTimeProvider();
        var scheduler = new SamplingScheduler(200, timeProvider: clock);
        var timestamps = new List<DateTimeOffset>();
        var values = new List<double>();

        for (int i = 0; i < 10; i++)
        {
            var pending = scheduler.WaitForNextTickAsync().AsTask();
            if (i > 0) clock.AdvanceBy(150);
            var tick = await pending.WaitAsync(TimeSpan.FromSeconds(2));
            timestamps.Add(tick.SampledAt);
            values.Add(220.0 + (i % 3) * 0.1);
            scheduler.MarkTickCompleted();
            clock.AdvanceBy(50);
        }

        var input = new DataQualitySeriesInput("Voltage", values)
        {
            Timestamps = timestamps,
            ElapsedMs = timestamps.Select(x => (long)(x - timestamps[0]).TotalMilliseconds).ToArray()
        };
        var first = DataQualityProcessor.ProcessSeries(input, DataQualityOptions.Default, "QTime", "Formal");
        var replay = DataQualityProcessor.ProcessSeries(input, DataQualityOptions.Default, "QTime", "Formal");

        Assert.Equal(first.ProcessedMean, replay.ProcessedMean, 12);
        Assert.Equal(first.Samples.Count, replay.Samples.Count);
        Assert.Equal(first.Alarms.Count, replay.Alarms.Count);
        Assert.DoesNotContain(first.Samples, x => x.Issues.HasFlag(DataQualityIssueFlags.TimestampDuplicate));
        for (int i = 1; i < timestamps.Count; i++)
            Assert.Equal(200, (timestamps[i] - timestamps[i - 1]).TotalMilliseconds, 6);
    }

    [Fact]
    public async Task RealClock_SampleCountNoOverlapAndNoEarlyTicks()
    {
        // P95 <= 20ms 需在产线工控机 + 真实仪表上验收；本机 Task.Delay(100) 抖动可达 100ms+，
        // 因此这里只验证与宿主负载无关的调度不变量：采样数、禁止重叠、不早于目标周期。
        var scheduler = new SamplingScheduler(200);
        int inFlight = 0;

        for (int i = 0; i < 10; i++)
        {
            var tick = await scheduler.WaitForNextTickAsync();
            Assert.Equal(i, tick.Index);
            Assert.Equal(0, Interlocked.Exchange(ref inFlight, 1)); // 不发生重叠采集
            await Task.Delay(45); // 模拟三路并读 + 计算
            Interlocked.Exchange(ref inFlight, 0);
            scheduler.MarkTickCompleted();
        }

        var metrics = scheduler.Metrics;
        Assert.Equal(10, metrics.SampleCount);
        Assert.Equal(9, metrics.IntervalsMs.Count);
        Assert.All(metrics.IntervalsMs, x => Assert.True(x >= 180, $"early tick: {x:0.0}ms"));
    }

    /// <summary>可控虚拟时钟：1 tick = 1ms，仅用于测试。</summary>
    private sealed class VirtualTimeProvider : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<VirtualTimer> _timers = new();
        private long _nowMs;

        public long ElapsedMs { get { lock (_gate) return _nowMs; } }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() { lock (_gate) return _nowMs; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(ElapsedMs);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new VirtualTimer(this, callback, state);
            lock (_gate) _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void AdvanceBy(double ms)
        {
            long target;
            lock (_gate) target = _nowMs + (long)Math.Round(ms);

            while (true)
            {
                VirtualTimer? due = null;
                long dueAt = long.MaxValue;
                lock (_gate)
                {
                    foreach (var t in _timers)
                    {
                        if (t.DueAt.HasValue && t.DueAt.Value <= target && t.DueAt.Value < dueAt)
                        {
                            due = t;
                            dueAt = t.DueAt.Value;
                        }
                    }
                }
                if (due == null) break;

                lock (_gate) _nowMs = dueAt;
                due.Fire();
            }

            lock (_gate) _nowMs = target;
        }

        private sealed class VirtualTimer : ITimer
        {
            private readonly VirtualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;

            public long? DueAt { get; private set; }

            public VirtualTimer(VirtualTimeProvider owner, TimerCallback callback, object? state)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_owner._gate)
                {
                    DueAt = dueTime == Timeout.InfiniteTimeSpan
                        ? null
                        : _owner._nowMs + (long)Math.Ceiling(dueTime.TotalMilliseconds);
                }
                return true;
            }

            public void Fire()
            {
                DueAt = null;
                _callback(_state);
            }

            public void Dispose()
            {
                lock (_owner._gate)
                {
                    DueAt = null;
                    _owner._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
