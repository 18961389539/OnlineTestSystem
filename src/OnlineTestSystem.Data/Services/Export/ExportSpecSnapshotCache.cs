using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 导出过程中的规格快照小容量缓存（同配方版本连续记录复用解析结果）。
/// 上限固定，避免不同快照无限占用内存；超过上限清空重新累积。
/// </summary>
internal sealed class ExportSpecSnapshotCache
{
    private const int MaxEntries = 64;
    private readonly Dictionary<string, SpecSnapshot?> _cache = new(StringComparer.Ordinal);

    public SpecSnapshot? Get(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        if (_cache.TryGetValue(json, out var cached)) return cached;

        var parsed = SpecSnapshot.TryParse(json);
        if (_cache.Count >= MaxEntries) _cache.Clear();
        _cache[json] = parsed;
        return parsed;
    }
}
