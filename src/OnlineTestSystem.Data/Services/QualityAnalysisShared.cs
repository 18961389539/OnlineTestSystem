using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 质量分析四个服务（Statistics / Alert / Advanced / Insight）共用的纯函数与数据结构。
///
/// 这些成员原本在每个服务里各抄一份：<c>IsOk</c> 抄 4 次、<c>FindModel</c> 抄 2 次、
/// <c>ItemOrder</c> / <c>BuildItemMap</c> / <c>RecordWithItems</c> 各抄 2 次。
/// 只要有一份被改（比如判定口径从 "OK" 改成兼容 "PASS"），四个页面的口径就会不一致，
/// 而这种不一致不会报错——它表现为「统计页说 98%，预警页说 95%」，现场只能靠人对数。
///
/// 两个 <c>Percentile</c> **刻意保留两个不同实现**：它们的语义本来就不同，
/// 合并会改变数值结果。这里用名字把区别写清楚，避免下一个人以为「一样的东西」而随手互换。
/// </summary>
internal static class QualityAnalysisShared
{
    /// <summary>良品判定文本。旧版有 "OK" / "ok" 混写，统一按忽略大小写比较。</summary>
    public const string OkValue = "OK";

    /// <summary>无状态的报告构建器：只做纯计算，可安全共享一个实例。</summary>
    private static readonly TestReportDataBuilder Builder = new();

    public static bool IsOk(string? value)
        => string.Equals(value, OkValue, StringComparison.OrdinalIgnoreCase);

    public static bool IsOk(TestRecord record) => IsOk(record.TestValue);

    public static VacuumModelSetting? FindModel(
        IReadOnlyDictionary<string, VacuumModelSetting> modelByName,
        string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return null;
        return modelByName.TryGetValue(modelName, out var model) ? model : null;
    }

    /// <summary>测量项在界面/报表里的固定顺序；未知项排到最后。</summary>
    public static int ItemOrder(string key)
    {
        int index = Array.IndexOf(QualityStatisticsKeys.ItemOrder, key);
        return index < 0 ? int.MaxValue : index;
    }

    /// <summary>把一条记录的实测值摊平成「指标键 → 测量项」，限值按所在机型的配方解析。</summary>
    public static IReadOnlyDictionary<string, MeasuredItem> BuildItemMap(
        TestRecord record,
        IReadOnlyDictionary<string, VacuumModelSetting> models)
    {
        models.TryGetValue(record.ModelName ?? string.Empty, out var model);
        return Builder.BuildMeasuredItems(record, model)
            .ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 按机型 / 产线筛选记录。
    /// 四个服务的过滤口径必须完全一致——以前洞察页漏了 LineNum，
    /// 按产线筛选时它会把全厂数据一起算进去，而且不报错，只是数字对不上。
    /// </summary>
    public static IQueryable<TestRecord> FilterRecords(IQueryable<TestRecord> records, QualityQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.ModelName))
            records = records.Where(x => x.ModelName == query.ModelName);
        if (query.LineNum.HasValue)
            records = records.Where(x => x.LineNum == query.LineNum.Value);
        if (!string.IsNullOrWhiteSpace(query.Standard))
        {
            string standard = query.Standard.Trim();
            records = records.Where(x => x.Standard == standard);
        }
        return records;
    }

    /// <summary>筛选 + 时间范围（左闭右开）。</summary>
    public static IQueryable<TestRecord> FilterRecordsInRange(IQueryable<TestRecord> records, QualityQuery query)
        => FilterRecords(records, query)
            .Where(x => x.AddTime >= query.RangeStart && x.AddTime < query.RangeEndExclusive);

    /// <summary>
    /// 最近秩法：取第 ⌊p·(n−1)⌋ 个样本值，不做插值。
    /// **入参必须已按升序排好**（调用方持有排序后的序列时用它，省一次排序）。
    /// </summary>
    public static double PercentileNearestRank(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0) return 0;
        int index = (int)Math.Floor(percentile * (sortedValues.Count - 1));
        if (index < 0) index = 0;
        if (index >= sortedValues.Count) index = sortedValues.Count - 1;
        return sortedValues[index];
    }

    /// <summary>
    /// 线性插值法：在相邻两个样本之间按位置插值，自己负责排序。
    /// 与 <see cref="PercentileNearestRank"/> 结果不同（尤其小样本），勿随手互换。
    /// </summary>
    public static double PercentileInterpolated(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0) return 0;

        var sorted = values.OrderBy(x => x).ToList();
        if (sorted.Count == 1) return sorted[0];

        double position = (sorted.Count - 1) * percentile;
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper) return sorted[lower];

        return sorted[lower] + (sorted[upper] - sorted[lower]) * (position - lower);
    }
}

/// <summary>一条测试记录 + 摊平后的实测项。质量分析的四个服务都按这个形状传递数据。</summary>
internal sealed record QualityRecordWithItems(
    TestRecord Record,
    IReadOnlyDictionary<string, MeasuredItem> Items);
