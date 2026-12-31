namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 旧的分类门闩入口，现统一委托给 <see cref="DatabaseWriteScheduler"/>：
/// 业务写入全部串行并通过优先级调度，维护/备份屏障语义保持不变。
/// 新代码请直接使用 <see cref="DatabaseWriteScheduler"/> 指定优先级与操作名。
/// </summary>
public static class DatabaseWriteGate
{
    /// <summary>普通统计/归档维护类写入（低优先级）。</summary>
    public static Task<IDisposable> EnterStatisticsAsync(CancellationToken ct = default)
        => DatabaseWriteScheduler.EnterAsync(DatabaseWritePriority.Low, "statistics", ct);

    /// <summary>审计与配置类写入（低优先级，不得影响测试主记录）。</summary>
    public static Task<IDisposable> EnterAuditAsync(CancellationToken ct = default)
        => DatabaseWriteScheduler.EnterAsync(DatabaseWritePriority.Low, "audit", ct);

    /// <summary>SPC 预警分析落库（低优先级）。</summary>
    public static Task<IDisposable> EnterQualityAlertsAsync(CancellationToken ct = default)
        => DatabaseWriteScheduler.EnterAsync(DatabaseWritePriority.Low, "quality-alerts", ct);

    /// <summary>
    /// 数据库恢复/归档专用：等所有在途与排队中的业务事务结束，并阻止新事务进入，直到返回值被 Dispose。
    /// </summary>
    public static Task<IDisposable> EnterMaintenanceAsync(CancellationToken ct = default)
        => DatabaseWriteScheduler.EnterMaintenanceAsync(ct);

    /// <summary>备份专用：只与恢复互斥，不影响正在进行的业务写入。</summary>
    public static Task<IDisposable> EnterBackupAsync(CancellationToken ct = default)
        => DatabaseWriteScheduler.EnterBackupAsync(ct);
}
