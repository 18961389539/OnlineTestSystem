namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 历史派生列（MeasuredItemMask / NgItemMask / SpecVersionKey）后台回填状态。
/// 未完成时仓储的历史筛选会走兼容路径，把尚未回填的旧记录一并纳入判定，
/// 避免回填期间按测量项/规格版本筛选漏掉历史数据。
/// </summary>
public interface ITestRecordIndexBackfillState
{
    bool IsComplete { get; }
}

/// <summary>历史索引回填进度快照（可持久化到 backfill_state 表）。</summary>
public sealed class BackfillProgress
{
    public long Processed { get; set; }
    public long Total { get; set; }
    public string LastRecId { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
}
