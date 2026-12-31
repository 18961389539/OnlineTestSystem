namespace OnlineTestSystem.Data.Services;

/// <summary>
/// SQLite 业务写入优先级（数值越小越优先）。
/// <para>
/// 调度器只决定等待队列里的下一个执行者，不能抢占已经开始的事务；
/// 因此低优先级事务本身必须尽量短小（批量写入、准备阶段放在锁外）。
/// </para>
/// </summary>
public enum DatabaseWritePriority
{
    /// <summary>最高：测试主记录、生产数量统计。</summary>
    Highest = 0,

    /// <summary>高：待补存结果、关键故障记录。</summary>
    High = 1,

    /// <summary>中：测试步骤、采样明细。</summary>
    Medium = 2,

    /// <summary>低：SPC 分析结果、普通统计与审计。</summary>
    Low = 3,

    /// <summary>最低：历史维护、归档清理。</summary>
    Lowest = 4
}
