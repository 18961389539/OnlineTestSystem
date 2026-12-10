namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 单进程数据库业务门闩。SQLite 可以串行化 SQL，但“读取链尾/统计后再 SaveChanges”
/// 是多个语句构成的业务事务，必须在事务外也保证只有一个调用方执行。
///
/// 门闩分两层：
/// • 业务层（Statistics / Audit / QualityAlerts）：只保证同类事务互斥，彼此仍可并发；
/// • 维护层（<see cref="EnterMaintenanceAsync"/>）：恢复数据库时独占，先挡新写入再等在途写完。
/// 只有维护层能跨类别协调——这正是以前“恢复只拿审计门闩”漏掉的部分：
/// 统计与告警写入在恢复窗口里照样能开连接，把刚删掉的 -wal/-shm 又建回来。
/// </summary>
public static class DatabaseWriteGate
{
    private static readonly SemaphoreSlim Statistics = new(1, 1);
    private static readonly SemaphoreSlim Audit = new(1, 1);
    private static readonly SemaphoreSlim QualityAlerts = new(1, 1);

    /// <summary>业务事务的共享侧 / 维护操作的独占侧。</summary>
    private static readonly AsyncMaintenanceGate Maintenance = new();

    /// <summary>
    /// 备份与恢复之间的互斥。备份不改库文件，所以不进维护层（那会让 VACUUM 期间
    /// 整个界面的审计写入排队几秒），但必须与恢复互斥，否则可能 VACUUM 到一个
    /// 正在被替换的文件，或者两边同时改锚定侧车。
    /// </summary>
    private static readonly SemaphoreSlim OperationLock = new(1, 1);

    public static Task<IDisposable> EnterStatisticsAsync(CancellationToken ct = default)
        => EnterAsync(Statistics, ct, exemptFromMaintenance: false);

    public static Task<IDisposable> EnterAuditAsync(CancellationToken ct = default)
        => EnterAsync(Audit, ct, exemptFromMaintenance: false);

    public static Task<IDisposable> EnterQualityAlertsAsync(CancellationToken ct = default)
        => EnterAsync(QualityAlerts, ct, exemptFromMaintenance: false);

    /// <summary>
    /// 数据库恢复专用：等所有在途业务事务结束，并阻止新事务进入，直到返回值被 Dispose。
    /// 调用方应保证此处不做长时间阻塞操作（界面应已进入恢复进度模态）。
    /// </summary>
    public static async Task<IDisposable> EnterMaintenanceAsync(CancellationToken ct = default)
    {
        IDisposable operation = await EnterAsync(OperationLock, ct, exemptFromMaintenance: true).ConfigureAwait(false);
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
        => EnterAsync(OperationLock, ct, exemptFromMaintenance: true);

    private static async Task<IDisposable> EnterAsync(
        SemaphoreSlim gate,
        CancellationToken ct,
        bool exemptFromMaintenance)
    {
        IDisposable? share = null;
        if (!exemptFromMaintenance)
            share = await Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);

        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // 排队期间被取消：共享侧登记必须撤回，否则独占侧永远等不到 _activeShares 归零。
            share?.Dispose();
            throw;
        }

        var gateHandle = new Releaser(gate);
        return share == null ? gateHandle : new CompositeReleaser(gateHandle, share);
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

            // 逆序释放；任一步异常都不能吞掉后一步，否则门闩会永久漏掉一个许可。
            try { first.Dispose(); }
            finally { second.Dispose(); }
        }
    }
}
