using OnlineTestSystem.Core.Models;

using static OnlineTestSystem.Data.Services.QualityAnalysisShared;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// SPC 分析所需的轻量测试记录投影。
/// 只携带正式过程数据判定、规格版本分组和 6 个受监控测量项，不加载原始采样 JSON、
/// 报告详情、操作员信息、无关环境字段和设备快照，用于增量窗口状态与重复计算。
/// </summary>
public sealed class SpcRecordProjection
{
    public const string InvalidVersionKey = "__invalid__";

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

    // ── 6 个受监控测量项：null 表示该记录/快照不包含该项 ─────────────────
    public double? Flow { get; init; }
    public double? OpenPower { get; init; }
    public double? OpenCurrent { get; init; }
    public double? InletPower { get; init; }
    public double? Efficiency { get; init; }
    public double? Vacuum { get; init; }

    /// <summary>报警消息单位所需的快照单位（缺省与旧算法一致）。</summary>
    public string FlowUnit { get; init; } = "L/s";
    public string VacuumUnit { get; init; } = "kPa";

    public bool IsOk => string.Equals(TestValue, "OK", StringComparison.OrdinalIgnoreCase);

    public bool TryGetItemValue(string itemKey, out double value)
    {
        double? v = itemKey switch
        {
            QualityStatisticsKeys.ItemFlow => Flow,
            QualityStatisticsKeys.ItemPower => OpenPower,
            QualityStatisticsKeys.ItemCurrent => OpenCurrent,
            QualityStatisticsKeys.ItemP2 => InletPower,
            QualityStatisticsKeys.ItemEfficiency => Efficiency,
            QualityStatisticsKeys.ItemVacuum => Vacuum,
            _ => null
        };
        if (v.HasValue)
        {
            value = v.Value;
            return true;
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
        var items = formal ? BuildItemMap(record, snapshot) : null;

        double? Value(string key)
            => items != null && items.TryGetValue(key, out var item) ? item.Value : null;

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
            Flow = Value(QualityStatisticsKeys.ItemFlow),
            OpenPower = Value(QualityStatisticsKeys.ItemPower),
            OpenCurrent = Value(QualityStatisticsKeys.ItemCurrent),
            InletPower = Value(QualityStatisticsKeys.ItemP2),
            Efficiency = Value(QualityStatisticsKeys.ItemEfficiency),
            Vacuum = Value(QualityStatisticsKeys.ItemVacuum),
            FlowUnit = snapshot?.FlowUnit ?? "L/s",
            VacuumUnit = snapshot != null
                ? TestStandardCatalog.VacuumUnitLabel(TestStandardCatalog.Parse(snapshot.Standard))
                : "kPa"
        };
    }
}
