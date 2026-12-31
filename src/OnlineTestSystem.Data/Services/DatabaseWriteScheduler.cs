using System.Diagnostics;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 统一 SQLite 写入调度器：所有业务写事务串行执行，等待队列按优先级出队。
/// <list type="bullet">
/// <item>已获得写锁的事务正常完成（不可抢占）；</item>
/// <item>写锁释放时永远先选中等待队列里优先级最高的任务，低优先级任务在主记录等待时暂缓启动；</item>
/// <item>同优先级按到达顺序 FIFO；</item>
/// <item>维护操作（恢复/归档）仍走独占屏障，先挡新写入再等在途写入结束；备份只与恢复互斥。</item>
/// </list>
/// </summary>
public static class DatabaseWriteScheduler
{
    private static readonly object Sync = new();
    private static readonly Queue<Waiter>[] WaitQueues = CreateQueues();

    /// <summary>
    /// 业务事务共享侧 / 维护操作独占侧。排队中的业务写入在进入优先级队列前已登记共享侧，
    /// 因此恢复/归档会等待它们全部完成，不会出现「库替换时还有排队写入随后开连接」。
    /// </summary>
    private static readonly AsyncMaintenanceGate Maintenance = new();

    /// <summary>备份与恢复互斥（不影响业务写入）。</summary>
    private static readonly SemaphoreSlim OperationLock = new(1, 1);

    private static bool _busy;

    /// <summary>
    /// 进入一次写事务。返回值必须 Dispose（建议 using），否则写锁不会释放。
    /// </summary>
    public static async Task<IDisposable> EnterAsync(
        DatabaseWritePriority priority,
        string operation,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ct.ThrowIfCancellationRequested();

        long requestedAt = Stopwatch.GetTimestamp();
        IDisposable share = await Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        IDisposable? handle = null;
        try
        {
            var waiter = new Waiter(priority, ct);
            lock (Sync)
            {
                WaitQueues[(int)priority].Enqueue(waiter);
                PumpLocked();
            }

            if (ct.CanBeCanceled)
                waiter.Registration = ct.Register(static state => Cancel((Waiter)state!), waiter);

            try
            {
                await waiter.Completion.Task.ConfigureAwait(false);
            }
            finally
            {
                waiter.Registration.Dispose();
            }

            long acquiredAt = Stopwatch.GetTimestamp();
            if (ct.IsCancellationRequested)
            {
                // 刚获批就已被取消：不占用写锁，直接把名额让给下一个等待者。
                ReleaseSlot();
                throw new OperationCanceledException(ct);
            }

            handle = new WriteHandle(priority, operation, requestedAt, acquiredAt, share);
            return handle;
        }
        catch
        {
            handle?.Dispose();
            share.Dispose();
            throw;
        }
    }

    public static Task<IDisposable> EnterHighestAsync(string operation, CancellationToken ct = default)
        => EnterAsync(DatabaseWritePriority.Highest, operation, ct);

    public static Task<IDisposable> EnterHighAsync(string operation, CancellationToken ct = default)
        => EnterAsync(DatabaseWritePriority.High, operation, ct);

    public static Task<IDisposable> EnterMediumAsync(string operation, CancellationToken ct = default)
        => EnterAsync(DatabaseWritePriority.Medium, operation, ct);

    public static Task<IDisposable> EnterLowAsync(string operation, CancellationToken ct = default)
        => EnterAsync(DatabaseWritePriority.Low, operation, ct);

    public static Task<IDisposable> EnterLowestAsync(string operation, CancellationToken ct = default)
        => EnterAsync(DatabaseWritePriority.Lowest, operation, ct);

    /// <summary>
    /// 数据库恢复/归档专用：等所有在途与排队中的业务事务结束，并阻止新事务进入，直到返回值被 Dispose。
    /// </summary>
    public static async Task<IDisposable> EnterMaintenanceAsync(CancellationToken ct = default)
    {
        IDisposable operation = await EnterOperationLockAsync(ct).ConfigureAwait(false);
        try
        {
            IDisposable exclusive = await Maintenance.EnterExclusiveAsync(ct).ConfigureAwait(false);
            // 释放顺序与获取相反：先放行写入，再允许下一次备份/恢复。
            return new CompositeReleaser(exclusive, operation);
        }
        catch
        {
            operation.Dispose();
            throw;
        }
    }

    /// <summary>备份专用：只与恢复互斥，不影响正在进行的业务写入。</summary>
    public static Task<IDisposable> EnterBackupAsync(CancellationToken ct = default)
        => EnterOperationLockAsync(ct);

    private static async Task<IDisposable> EnterOperationLockAsync(CancellationToken ct)
    {
        await OperationLock.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(OperationLock);
    }

    private static Queue<Waiter>[] CreateQueues()
    {
        var queues = new Queue<Waiter>[Enum.GetValues<DatabaseWritePriority>().Length];
        for (int i = 0; i < queues.Length; i++) queues[i] = new Queue<Waiter>();
        return queues;
    }

    private static void Cancel(Waiter waiter)
    {
        lock (Sync)
        {
            if (waiter.State != WaiterState.Waiting) return;
            waiter.State = WaiterState.Cancelled;
            waiter.Completion.TrySetCanceled(waiter.Token);
        }
    }

    /// <summary>释放写锁并挑选下一个等待者；调用方必须持有 <see cref="Sync"/>。</summary>
    private static void PumpLocked()
    {
        if (_busy) return;

        for (int priority = 0; priority < WaitQueues.Length; priority++)
        {
            Queue<Waiter> queue = WaitQueues[priority];
            while (queue.Count > 0)
            {
                Waiter waiter = queue.Dequeue();
                if (waiter.State != WaiterState.Waiting) continue;

                _busy = true;
                waiter.State = WaiterState.Granted;
                if (HasWaitingLowerPriority(priority))
                    DatabaseWriteMetrics.RecordDeferredLowPriorityStart();
                waiter.Completion.TrySetResult(true);
                return;
            }
        }
    }

    private static bool HasWaitingLowerPriority(int priority)
    {
        for (int i = priority + 1; i < WaitQueues.Length; i++)
        {
            Queue<Waiter> queue = WaitQueues[i];
            if (queue.Count == 0) continue;
            foreach (Waiter waiter in queue)
            {
                if (waiter.State == WaiterState.Waiting) return true;
            }
        }
        return false;
    }

    private static void ReleaseSlot()
    {
        lock (Sync)
        {
            _busy = false;
            PumpLocked();
        }
    }

    private enum WaiterState
    {
        Waiting,
        Granted,
        Cancelled
    }

    private sealed class Waiter
    {
        public Waiter(DatabaseWritePriority priority, CancellationToken token)
        {
            Priority = priority;
            Token = token;
        }

        public DatabaseWritePriority Priority { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration;
        public WaiterState State = WaiterState.Waiting;
    }

    private sealed class WriteHandle : IDisposable
    {
        private readonly string _operation;
        private readonly DatabaseWritePriority _priority;
        private readonly long _requestedAt;
        private readonly long _acquiredAt;
        private readonly IDisposable _share;
        private int _disposed;

        public WriteHandle(
            DatabaseWritePriority priority,
            string operation,
            long requestedAt,
            long acquiredAt,
            IDisposable share)
        {
            _priority = priority;
            _operation = operation;
            _requestedAt = requestedAt;
            _acquiredAt = acquiredAt;
            _share = share;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            long releasedAt = Stopwatch.GetTimestamp();
            try
            {
                ReleaseSlot();
            }
            finally
            {
                _share.Dispose();
            }
            DatabaseWriteMetrics.Record(
                _operation,
                _priority,
                Stopwatch.GetElapsedTime(_requestedAt, _acquiredAt),
                Stopwatch.GetElapsedTime(_acquiredAt, releasedAt));
        }
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            gate.Release();
        }
    }

    private sealed class CompositeReleaser(IDisposable first, IDisposable second) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { first.Dispose(); }
            finally { second.Dispose(); }
        }
    }
}
