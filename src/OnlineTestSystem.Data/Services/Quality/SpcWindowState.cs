using System.Text.Json.Serialization;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 某一查询范围（机型/产线/标准 + 日期窗口）的 SPC 增量窗口状态。
/// 保存窗口内完整的轻量投影序列，而不是截断最近若干条：
/// 控制线的均值/移动极差与连续偏移等规则仍基于完整七天分布，结果与全量算法等价。
/// </summary>
public sealed class SpcWindowState
{
    /// <summary>投影结构版本：测量项集合由固定 6 项改为动态字典后必须递增，旧缓存自动重建。</summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string ScopeKey { get; set; } = string.Empty;
    public DateTime RangeStart { get; set; }
    public DateTime RangeEndExclusive { get; set; }
    public int DatabaseRecordCount { get; set; }
    public string AnalyzerVersion { get; set; } = string.Empty;
    public string SettingsKey { get; set; } = string.Empty;
    public List<SpcRecordProjection> Records { get; set; } = new();

    [JsonIgnore] internal HashSet<string> RecIds { get; private set; } = new(StringComparer.Ordinal);

    [JsonIgnore] internal HashSet<string> ModelVersionKeys { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore] public DateTime? MinAddTime => Records.Count > 0 ? Records[0].AddTime : null;

    [JsonIgnore] public DateTime? MaxAddTime => Records.Count > 0 ? Records[^1].AddTime : null;

    public bool ContainsRecId(string recId) => RecIds.Contains(recId);

    public bool ContainsVersion(string modelName, string versionKey)
        => ModelVersionKeys.Contains(VersionLookupKey(modelName, versionKey));

    public static SpcWindowState Create(
        string scopeKey,
        DateTime rangeStart,
        DateTime rangeEndExclusive,
        IEnumerable<SpcRecordProjection> records,
        string analyzerVersion)
    {
        var ordered = records
            .Where(x => x != null)
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId ?? string.Empty, StringComparer.Ordinal)
            .ToList();

        var state = new SpcWindowState
        {
            SchemaVersion = CurrentSchemaVersion,
            ScopeKey = scopeKey,
            RangeStart = rangeStart,
            RangeEndExclusive = rangeEndExclusive,
            AnalyzerVersion = analyzerVersion,
            Records = ordered,
            DatabaseRecordCount = ordered.Count
        };
        state.RebuildIndex();
        return state;
    }

    internal void RebuildIndex()
    {
        RecIds = new HashSet<string>(StringComparer.Ordinal);
        ModelVersionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Records == null)
        {
            Records = new List<SpcRecordProjection>();
            return;
        }

        foreach (var record in Records)
        {
            RecIds.Add(record.RecId ?? string.Empty);
            if (record.IsFormal)
                ModelVersionKeys.Add(VersionLookupKey(record.ModelName, record.SpecVersionKey));
        }
    }

    internal bool IsSortedAndUnique()
    {
        if (Records == null) return false;
        if (Records.Count == 0) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Records.Count; i++)
        {
            var current = Records[i];
            if (current == null) return false;
            if (!seen.Add(current.RecId ?? string.Empty)) return false;
            if (i > 0 && Compare(Records[i - 1], current) > 0) return false;
        }
        return true;
    }

    internal void Append(IReadOnlyList<SpcRecordProjection> newRecords)
    {
        if (newRecords == null || newRecords.Count == 0) return;

        bool needsSort = false;
        for (int i = 0; i < newRecords.Count; i++)
        {
            var record = newRecords[i];
            if (record == null) continue;
            if (!RecIds.Add(record.RecId ?? string.Empty)) continue;
            if (Records.Count > 0 && Compare(Records[^1], record) > 0)
                needsSort = true;
            Records.Add(record);
            if (record.IsFormal)
                ModelVersionKeys.Add(VersionLookupKey(record.ModelName, record.SpecVersionKey));
        }

        if (needsSort)
            Records.Sort(Compare);
        DatabaseRecordCount = Records.Count;
    }

    internal static int Compare(SpcRecordProjection left, SpcRecordProjection right)
    {
        int time = left.AddTime.CompareTo(right.AddTime);
        return time != 0 ? time : string.CompareOrdinal(left.RecId, right.RecId);
    }

    private static string VersionLookupKey(string? modelName, string? versionKey)
        => (modelName ?? string.Empty) + "\u001F" + (versionKey ?? string.Empty);
}
