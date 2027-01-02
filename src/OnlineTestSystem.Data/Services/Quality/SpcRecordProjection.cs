using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// SPC 分析所需的轻量测试记录投影。
/// 只携带正式过程数据判定、规格版本分组和「该记录快照下参与判定的全部测量项」，
/// 不加载原始采样 JSON、报告详情、操作员信息、无关环境字段和设备快照，用于增量窗口状态与重复计算。
///
/// 测量项集合随配方分步判定项动态变化（全开/各效率孔位/全闭及其派生量），
/// 因此用字典保存而不是固定 6 个字段。
/// </summary>
public sealed class SpcRecordProjection
{
    public const string InvalidVersionKey = "__invalid__";

    private static readonly TestReportDataBuilder Builder = new();

    public string RecId { get; init; } = string.Empty;
    public DateTime AddTime { get; init; }
    public string ModelName { get; init; } = string.Empty;
    public int LineNum { get; init; }
    public string Standard { get; init; } = string.Empty;
    public string TestValue { get; init; } = "NG";
    public string TestVerdict { get; init; } = string.Empty;

    /// <summary>规格版本键；无有效规格快照时为 <see cref="InvalidVersionKey"/>。</summary>
    public string SpecVersionKey { get; init; } = InvalidVersionKey;

    /// <summary>是否属于正式过程数据（排除模拟/演示、设备异常、无效/未完成测量）。</summary>
    public bool IsFormal { get; init; }

    /// <summary>受监控测量项：键 → 实测值。缺失某项即表示该记录/快照不监控该项。</summary>
    public Dictionary<string, double>? Items { get; init; }

    /// <summary>报警消息单位所需的快照单位（缺省与旧算法一致）。</summary>
    public string FlowUnit { get; init; } = "L/s";
    public string VacuumUnit { get; init; } = "kPa";

    public bool IsOk => string.Equals(TestValue, "OK", StringComparison.OrdinalIgnoreCase);

    public bool TryGetItemValue(string itemKey, out double value)
    {
        if (Items != null)
        {
            if (Items.TryGetValue(itemKey, out value)) return true;
            foreach (var pair in Items)
            {
                if (string.Equals(pair.Key, itemKey, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }
        }
        value = 0;
        return false;
    }

    /// <summary>从完整/轻量 TestRecord 构造投影；规格快照只解析一次。</summary>
    public static SpcRecordProjection FromRecord(TestRecord record, SpecSnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        snapshot ??= SpecSnapshot.TryParse(record.SpecSnapshotJson);

        bool formal = QualityRecordData.ClassifyProcessData(record, snapshot) == QualityFormalExclusion.None;
        var monitored = formal ? QualityItemSnapshot.BuildMonitoredItemMap(record, snapshot, Builder) : null;

        return new SpcRecordProjection
        {
            RecId = record.RecId ?? string.Empty,
            AddTime = record.AddTime,
            ModelName = record.ModelName ?? string.Empty,
            LineNum = record.LineNum,
            Standard = record.Standard ?? string.Empty,
            TestValue = record.TestValue ?? string.Empty,
            TestVerdict = record.TestVerdict ?? string.Empty,
            SpecVersionKey = snapshot == null ? InvalidVersionKey : QualityStatisticsService.SnapshotKey(snapshot),
            IsFormal = formal,
            Items = monitored == null
                ? null
                : monitored.ToDictionary(pair => pair.Key, pair => pair.Value.Value, StringComparer.OrdinalIgnoreCase),
            FlowUnit = snapshot?.FlowUnit ?? "L/s",
            VacuumUnit = snapshot != null
                ? TestStandardCatalog.VacuumUnitLabel(TestStandardCatalog.Parse(snapshot.Standard))
                : "kPa"
        };
    }
}
