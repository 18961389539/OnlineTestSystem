using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 维护闸的并发语义。恢复数据库时要独占所有业务写入，备份只需与恢复互斥，
/// 两者的边界靠 <see cref="DatabaseWriteGate"/> 保证，这里逐条锁死。
/// </summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class DatabaseWriteGateTests
{
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Maintenance_IsExclusiveAgainstAuditWrites()
    {
        var auditHeld = new TaskCompletionSource();
        var releaseAudit = new TaskCompletionSource();

        Task business = Task.Run(async () =>
        {
            using var handle = await DatabaseWriteGate.EnterAuditAsync();
            auditHeld.SetResult();
            await releaseAudit.Task;
        });

        await auditHeld.Task.WaitAsync(GiveUp);

        // 业务事务还持着共享侧：维护请求必须排队，不能直接拿到独占。
        Task<IDisposable> maintenance = DatabaseWriteGate.EnterMaintenanceAsync();
        await Task.Delay(80);
        Assert.False(maintenance.IsCompleted, "维护锁在业务写入未结束时就授予了");

        releaseAudit.SetResult();
        using var exclusive = await maintenance.WaitAsync(GiveUp);

        // 独占期间新写入要排队
        Task<IDisposable> blocked = DatabaseWriteGate.EnterAuditAsync();
        await Task.Delay(80);
        Assert.False(blocked.IsCompleted, "独占期间新写入没有被挡住");

        exclusive.Dispose();
        using var resumed = await blocked.WaitAsync(GiveUp);
        await business.WaitAsync(GiveUp);
    }

    [Fact]
    public async Task Backup_DoesNotBlockBusinessWrites()
    {
        using var backup = await DatabaseWriteGate.EnterBackupAsync();

        // VACUUM 期间不应让界面上的业务写入排队。业务写入已统一串行调度，
        // 这里逐类获取后立即释放，验证备份不阻挡任何类别。
        using (await DatabaseWriteGate.EnterAuditAsync().WaitAsync(GiveUp)) { }
        using (await DatabaseWriteGate.EnterStatisticsAsync().WaitAsync(GiveUp)) { }
        using (await DatabaseWriteGate.EnterQualityAlertsAsync().WaitAsync(GiveUp)) { }
    }

    [Fact]
    public async Task Backup_IsMutuallyExclusiveWithRestore()
    {
        using var backup = await DatabaseWriteGate.EnterBackupAsync();

        Task<IDisposable> maintenance = DatabaseWriteGate.EnterMaintenanceAsync();
        await Task.Delay(80);
        Assert.False(maintenance.IsCompleted, "备份进行中不应允许启动恢复");

        backup.Dispose();
        using var exclusive = await maintenance.WaitAsync(GiveUp);
    }

    [Fact]
    public async Task CancelledSharedRequest_DoesNotLeakShareSlot()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => DatabaseWriteGate.EnterAuditAsync(cts.Token));

        // 共享计数若泄漏，这次独占会一直等到 GiveUp
        using var exclusive = await DatabaseWriteGate.EnterMaintenanceAsync().WaitAsync(GiveUp);
    }

    [Fact]
    public async Task CancelledMaintenanceRequest_DoesNotBlockFutureWrites()
    {
        var auditHeld = new TaskCompletionSource();
        var releaseAudit = new TaskCompletionSource();

        Task business = Task.Run(async () =>
        {
            using var handle = await DatabaseWriteGate.EnterAuditAsync();
            auditHeld.SetResult();
            await releaseAudit.Task;
        });

        await auditHeld.Task.WaitAsync(GiveUp);

        using var cts = new CancellationTokenSource();
        Task<IDisposable> maintenance = DatabaseWriteGate.EnterMaintenanceAsync(cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => maintenance);

        // 取消后必须撤销独占意图：否则之后所有业务写入会永久排队
        releaseAudit.SetResult();
        using var write = await DatabaseWriteGate.EnterAuditAsync().WaitAsync(GiveUp);
        await business.WaitAsync(GiveUp);
    }

    [Fact]
    public async Task ReleaserIsIdempotent()
    {
        IDisposable handle = await DatabaseWriteGate.EnterAuditAsync();
        handle.Dispose();
        handle.Dispose(); // 双释放不能把信号量涨到 2，否则并发互斥失效

        using var first = await DatabaseWriteGate.EnterAuditAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Task<IDisposable> second = DatabaseWriteGate.EnterAuditAsync();
        await Task.Delay(50);
        Assert.False(second.IsCompleted, "双释放导致门闩容量被撑大");

        first.Dispose();
        using var ok = await second.WaitAsync(GiveUp);
    }
}
