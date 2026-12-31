using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 统一写入调度器：优先级插队、不可抢占、取消清理、指标采集。
/// </summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class DatabaseWriteSchedulerTests
{
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task HigherPriorityStartsBeforeAlreadyWaitingLowerPriority()
    {
        var order = new List<string>();
        var lowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var highStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IDisposable? holder = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Medium, "sched-test-holder", CancellationToken.None);
        try
        {
            Task low = Task.Run(async () =>
            {
                lowStarted.SetResult();
                using var handle = await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Low, "sched-test-low", CancellationToken.None);
                lock (order) order.Add("low");
            });
            await lowStarted.Task.WaitAsync(GiveUp);
            await Task.Delay(60);
            Assert.False(low.IsCompleted, "低优先级任务不应在主记录等待时启动");

            Task high = Task.Run(async () =>
            {
                highStarted.SetResult();
                using var handle = await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Highest, "sched-test-high", CancellationToken.None);
                lock (order) order.Add("high");
            });
            await highStarted.Task.WaitAsync(GiveUp);
            await Task.Delay(60);
            Assert.False(high.IsCompleted, "写锁被占用时高优先级也必须等待");

            holder.Dispose();
            holder = null;

            await Task.WhenAll(high, low).WaitAsync(GiveUp);
        }
        finally
        {
            holder?.Dispose();
        }

        Assert.Equal(new[] { "high", "low" }, order);
    }

    [Fact]
    public async Task RunningLowPriorityTransactionIsNotPreempted()
    {
        IDisposable? holder = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Low, "sched-test-running-low", CancellationToken.None);
        try
        {
            Task high = Task.Run(async () =>
            {
                using var handle = await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Highest, "sched-test-waiting-high", CancellationToken.None);
            });

            await Task.Delay(80);
            Assert.False(high.IsCompleted, "已经开始的事务应正常完成，不能被抢占");

            holder.Dispose();
            holder = null;
            await high.WaitAsync(GiveUp);
        }
        finally
        {
            holder?.Dispose();
        }
    }

    [Fact]
    public async Task DeferredLowPriorityStartIsCountedWhenHigherPriorityJumpsAhead()
    {
        long before = DatabaseWriteMetrics.DeferredLowPriorityStarts;
        IDisposable? holder = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Medium, "sched-test-defer-holder", CancellationToken.None);
        try
        {
            Task low = Task.Run(async () =>
            {
                using var handle = await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Low, "sched-test-defer-low", CancellationToken.None);
            });
            await Task.Delay(50);
            Task high = Task.Run(async () =>
            {
                using var handle = await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Highest, "sched-test-defer-high", CancellationToken.None);
            });
            await Task.Delay(50);

            holder.Dispose();
            holder = null;
            await Task.WhenAll(high, low).WaitAsync(GiveUp);
        }
        finally
        {
            holder?.Dispose();
        }

        Assert.True(DatabaseWriteMetrics.DeferredLowPriorityStarts > before,
            "高优先级插队时低优先级应被记一次延后启动");
    }

    [Fact]
    public async Task CancelledWaiterDoesNotBlockNextAcquisition()
    {
        IDisposable holder = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.High, "sched-test-cancel-holder", CancellationToken.None);
        try
        {
            using var cts = new CancellationTokenSource();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<IDisposable> canceled = Task.Run(async () =>
            {
                started.SetResult();
                return await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Low, "sched-test-cancelled", cts.Token);
            });
            await started.Task.WaitAsync(GiveUp);
            await Task.Delay(40);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.WaitAsync(GiveUp));
        }
        finally
        {
            holder.Dispose();
        }

        using var next = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Highest, "sched-test-after-cancel", CancellationToken.None)
            .WaitAsync(GiveUp);
    }

    [Fact]
    public async Task MetricsRecordWaitAndHoldDurations()
    {
        string operation = "sched-test-metrics-" + Guid.NewGuid().ToString("N");
        IDisposable holder = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Low, "sched-test-metrics-holder", CancellationToken.None);
        Task waiter;
        try
        {
            waiter = Task.Run(async () =>
            {
                using var handle = await DatabaseWriteScheduler.EnterAsync(
                    DatabaseWritePriority.Highest, operation, CancellationToken.None);
            });
            await Task.Delay(80);
        }
        finally
        {
            holder.Dispose();
        }
        await waiter.WaitAsync(GiveUp);

        DatabaseWriteMetricSnapshot? snapshot = DatabaseWriteMetrics.GetSnapshot(operation);
        Assert.NotNull(snapshot);
        Assert.Equal(1, snapshot!.SampleCount);
        Assert.Equal(DatabaseWritePriority.Highest, snapshot.Priority);
        Assert.True(snapshot.WaitP95Ms >= 40, $"等待耗时应包含排队时间，实际 {snapshot.WaitP95Ms:F2} ms");
        Assert.True(snapshot.HoldP95Ms >= 0);
    }
}
