using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 历史 testrecord 派生列回填服务：启动时只读取/初始化状态，不在启动路径同步扫全表。
/// <para>
/// 特征：
/// · 已完成回填：状态表直接返回，不触碰 testrecord（不再做全表/空查询探测）；
/// · 未完成：按 (AddTime, RecId) 分批处理未回填行，查询命中部分索引
///   <c>IX_testrecord_backfill_pending</c>，每批提交一次并把进度写回状态表；
/// · 中途退出后再次启动从剩余未回填行继续（进度以状态表 + 实际未回填行为准）；
/// · 每批写入走数据库写入调度器的最低优先级，生产测试进行中主动暂停让路。
/// </para>
/// </summary>
public sealed class TestRecordIndexBackfillService : ITestRecordIndexBackfillState
{
    public const int DefaultBatchSize = 500;

    private static readonly TimeSpan DefaultIdlePause = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan DefaultProductionBusyPause = TimeSpan.FromMilliseconds(750);

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly int _batchSize;
    private readonly TimeSpan _idlePause;
    private readonly TimeSpan _productionBusyPause;
    private readonly object _sync = new();

    private BackfillProgress _progress = new();
    private volatile bool _isComplete;

    public TestRecordIndexBackfillService(
        IDbContextFactory<AppDbContext> factory,
        int batchSize = DefaultBatchSize,
        TimeSpan? idlePause = null,
        TimeSpan? productionBusyPause = null)
    {
        if (batchSize < 1) throw new ArgumentOutOfRangeException(nameof(batchSize));
        _factory = factory;
        _batchSize = batchSize;
        _idlePause = idlePause ?? DefaultIdlePause;
        _productionBusyPause = productionBusyPause ?? DefaultProductionBusyPause;
    }

    /// <summary>回填是否已完成；仓储在未完成时为派生列筛选启用兼容查询。</summary>
    public bool IsComplete => _isComplete;

    /// <summary>当前回填进度快照（每次返回副本）。</summary>
    public BackfillProgress Progress
    {
        get
        {
            lock (_sync) return CloneLocked();
        }
    }

    /// <summary>每批提交后触发，用于界面/运维观察进度；事件在后台线程触发。</summary>
    public event Action<BackfillProgress>? ProgressChanged;

    /// <summary>
    /// 启动初始化：读取持久化进度；已完成直接返回（不访问 testrecord）；
    /// 未完成时用部分索引做一次 EXISTS 探测，新库/已迁移库在此立即标记完成。
    /// </summary>
    public async Task<BackfillProgress> InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await EnsureSchemaIfMissingAsync(db, ct);

        BackfillStateRow? row = await ReadStateAsync(db, ct);
        if (row is { IsCompleted: not 0 })
        {
            var completed = new BackfillProgress
            {
                Processed = row.Processed,
                Total = row.Total,
                LastRecId = row.LastRecId ?? string.Empty,
                IsCompleted = true
            };
            SetState(completed, completed: true);
            return Progress;
        }

        bool hasPending = await HasPendingRowsAsync(db, ct);
        BackfillProgress next;
        if (row == null)
        {
            next = new BackfillProgress();
        }
        else
        {
            next = new BackfillProgress
            {
                Processed = row.Processed,
                Total = row.Total,
                LastRecId = row.LastRecId ?? string.Empty
            };
        }

        if (!hasPending)
        {
            // 没有遗留的未回填行：总进度收口为已处理量，之后启动只剩状态表一次主键查询。
            next.Total = next.Processed;
            next.IsCompleted = true;
            await WriteStateAsync(db, next, ct);
            SetState(next, completed: true);
            return Progress;
        }

        next.IsCompleted = false;
        await WriteStateAsync(db, next, ct);
        SetState(next, completed: false);
        return Progress;
    }

    /// <summary>
    /// 后台分批回填。生产测试进行中（<paramref name="isProductionActive"/> 返回 true）主动暂停让路；
    /// 每批保存走 DatabaseWritePriority.Lowest，主记录写入可插队。
    /// </summary>
    public async Task<BackfillProgress> RunAsync(
        CancellationToken ct = default,
        Func<bool>? isProductionActive = null)
    {
        if (!_isComplete)
        {
            await InitializeAsync(ct).ConfigureAwait(false);
        }
        if (_isComplete) return Progress;

        long pendingCount = await CountPendingAsync(ct).ConfigureAwait(false);
        lock (_sync)
        {
            // Total 以当前遗留量 + 已处理量为准，避免重复统计。
            _progress.Total = _progress.Processed + pendingCount;
        }
        if (pendingCount == 0)
        {
            return await CompleteAsync(ct).ConfigureAwait(false);
        }

        while (!_isComplete)
        {
            ct.ThrowIfCancellationRequested();
            if (isProductionActive?.Invoke() == true)
            {
                await Task.Delay(_productionBusyPause, ct).ConfigureAwait(false);
                continue;
            }

            bool completedNow = false;
            int processed = 0;

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            // 读取放在写入调度器之外：只有真正写库（SaveChanges + 进度状态）才占用最低优先级写槽，
            // 避免大批读取占用写锁时间。
            var batch = await PendingQuery(db)
                .Take(_batchSize)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (batch.Count == 0)
            {
                if (!_isComplete)
                {
                    using (await DatabaseWriteScheduler
                               .EnterAsync(DatabaseWritePriority.Lowest, "index-backfill", ct)
                               .ConfigureAwait(false))
                    {
                        BackfillProgress done;
                        lock (_sync)
                        {
                            _progress.IsCompleted = true;
                            done = CloneLocked();
                        }
                        await WriteStateAsync(db, done, ct).ConfigureAwait(false);
                    }
                    _isComplete = true;
                    ProgressChanged?.Invoke(Progress);
                }
                break;
            }

            foreach (var record in batch)
                TestRecordItemIndex.ApplyTo(record);

            // 不足一批说明这是最后一批，与数据落库同一事务提交完成状态。
            bool isLastBatch = batch.Count < _batchSize;
            BackfillProgress next;
            lock (_sync)
            {
                next = CloneLocked();
                next.Processed += batch.Count;
                next.LastRecId = batch[^1].RecId;
                next.IsCompleted = isLastBatch;
            }

            using (await DatabaseWriteScheduler
                       .EnterAsync(DatabaseWritePriority.Lowest, "index-backfill", ct)
                       .ConfigureAwait(false))
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await WriteStateAsync(db, next, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }

            lock (_sync)
            {
                _progress.Processed = next.Processed;
                _progress.Total = next.Total;
                _progress.LastRecId = next.LastRecId;
                _progress.IsCompleted = next.IsCompleted;
            }
            processed = batch.Count;
            completedNow = isLastBatch;
            if (isLastBatch) _isComplete = true;

            if (processed > 0) ProgressChanged?.Invoke(Progress);
            if (completedNow) break;
            if (!_isComplete && _idlePause > TimeSpan.Zero)
                await Task.Delay(_idlePause, ct).ConfigureAwait(false);
        }

        return Progress;
    }

    private async Task<BackfillProgress> CompleteAsync(CancellationToken ct)
    {
        using (await DatabaseWriteScheduler
                   .EnterAsync(DatabaseWritePriority.Lowest, "index-backfill", ct)
                   .ConfigureAwait(false))
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            BackfillProgress done;
            lock (_sync)
            {
                _progress.IsCompleted = true;
                done = CloneLocked();
            }
            await WriteStateAsync(db, done, ct).ConfigureAwait(false);
        }
        _isComplete = true;
        ProgressChanged?.Invoke(Progress);
        return Progress;
    }

    private static async Task EnsureSchemaIfMissingAsync(AppDbContext db, CancellationToken ct)
    {
        // 正常启动时 DatabaseInitializer 已建好表与部分索引：这里只做只读检查，
        // 不执行任何 DDL/写事务，避免后台任务刚启动就与恢复写入争抢写锁。
        int present = await db.Database
            .SqlQueryRaw<int>(
                "SELECT COUNT(*) AS \"Value\" FROM sqlite_master " +
                "WHERE (type = 'table' AND name = 'backfill_state') " +
                "OR (type = 'index' AND name = 'IX_testrecord_backfill_pending')")
            .SingleAsync(ct)
            .ConfigureAwait(false);
        if (present < 2)
            await DatabaseInitializer.EnsureBackfillSchemaAsync(db, ct).ConfigureAwait(false);
    }

    private static IQueryable<Core.Models.TestRecord> PendingQuery(AppDbContext db)
        => db.TestRecords
            .Where(x => x.MeasuredItemMask == null)
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId);

    private async Task<long> CountPendingAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Database
            .SqlQueryRaw<long>(
                "SELECT COUNT(*) AS \"Value\" FROM \"testrecord\" WHERE \"MeasuredItemMask\" IS NULL")
            .SingleAsync(ct)
            .ConfigureAwait(false);
    }

    private static async Task<bool> HasPendingRowsAsync(AppDbContext db, CancellationToken ct)
    {
        int exists = await db.Database
            .SqlQueryRaw<int>(
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM \"testrecord\" WHERE \"MeasuredItemMask\" IS NULL LIMIT 1) " +
                "THEN 1 ELSE 0 END AS \"Value\"")
            .SingleAsync(ct)
            .ConfigureAwait(false);
        return exists != 0;
    }

    private static async Task<BackfillStateRow?> ReadStateAsync(AppDbContext db, CancellationToken ct)
    {
        return await db.Database
            .SqlQueryRaw<BackfillStateRow>(
                "SELECT \"Processed\" AS \"Processed\", \"Total\" AS \"Total\", " +
                "\"LastRecId\" AS \"LastRecId\", \"IsCompleted\" AS \"IsCompleted\" " +
                "FROM \"backfill_state\" WHERE \"TaskKey\" = {0}",
                DatabaseInitializer.BackfillTaskKey)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
    }

    private static Task WriteStateAsync(AppDbContext db, BackfillProgress progress, CancellationToken ct)
    {
        return db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"backfill_state\" (\"TaskKey\", \"Processed\", \"Total\", \"LastRecId\", \"IsCompleted\", \"UpdatedAt\") " +
            "VALUES ({0}, {1}, {2}, {3}, {4}, {5}) " +
            "ON CONFLICT(\"TaskKey\") DO UPDATE SET " +
            "\"Processed\" = excluded.\"Processed\", \"Total\" = excluded.\"Total\", " +
            "\"LastRecId\" = excluded.\"LastRecId\", \"IsCompleted\" = excluded.\"IsCompleted\", " +
            "\"UpdatedAt\" = excluded.\"UpdatedAt\"",
            new object[]
            {
                DatabaseInitializer.BackfillTaskKey,
                progress.Processed,
                progress.Total,
                progress.LastRecId ?? string.Empty,
                progress.IsCompleted ? 1 : 0,
                DateTime.Now
            },
            ct);
    }

    private void SetState(BackfillProgress progress, bool completed)
    {
        lock (_sync)
        {
            _progress = new BackfillProgress
            {
                Processed = progress.Processed,
                Total = progress.Total,
                LastRecId = progress.LastRecId ?? string.Empty,
                IsCompleted = progress.IsCompleted
            };
        }
        _isComplete = completed;
    }

    private BackfillProgress CloneLocked() => new()
    {
        Processed = _progress.Processed,
        Total = _progress.Total,
        LastRecId = _progress.LastRecId,
        IsCompleted = _progress.IsCompleted
    };

    private sealed class BackfillStateRow
    {
        public long Processed { get; set; }
        public long Total { get; set; }
        public string? LastRecId { get; set; }
        public int IsCompleted { get; set; }
    }
}
