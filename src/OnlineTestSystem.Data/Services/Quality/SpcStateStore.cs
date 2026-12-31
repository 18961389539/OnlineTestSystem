using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// SPC 窗口状态的缓存与持久化。
/// 内存中按 Scope 保存单个当前窗口；磁盘采用「快照 + 追加日志」，
/// 正常新增记录只追加一行轻量投影，不重写整份七天明细。
/// 任何读取/校验失败都视为缓存损坏并交由重建服务全量重建。
/// </summary>
public sealed class SpcStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly ConcurrentDictionary<string, StoreCache> SharedCaches = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, SpcWindowState> _memory;
    private readonly ConcurrentDictionary<string, CacheStamp> _stamps;
    private readonly object _ioGate;

    public string? DirectoryPath { get; }

    public SpcStateStore(string? directoryPath = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            DirectoryPath = null;
            _memory = new ConcurrentDictionary<string, SpcWindowState>(StringComparer.Ordinal);
            _stamps = new ConcurrentDictionary<string, CacheStamp>(StringComparer.Ordinal);
            _ioGate = new object();
        }
        else
        {
            DirectoryPath = Path.GetFullPath(directoryPath);
            // 同进程内多个服务实例共享磁盘缓存对应的内存状态，避免重建/重启路径反复反序列化大窗口；
            // 每次读取仍会校验文件戳，外部改动或损坏时照常丢弃并重建。
            var shared = SharedCaches.GetOrAdd(DirectoryPath, _ => new StoreCache());
            _memory = shared.Memory;
            _stamps = shared.Stamps;
            _ioGate = shared.IoGate;
        }
    }

    private sealed class StoreCache
    {
        public ConcurrentDictionary<string, SpcWindowState> Memory { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, CacheStamp> Stamps { get; } = new(StringComparer.Ordinal);
        public object IoGate { get; } = new();
    }

    public bool TryLoad(string scopeKey, out SpcWindowState? state)
    {
        if (_memory.TryGetValue(scopeKey, out var cached))
        {
            if (DirectoryPath == null || MatchesDiskStamp(scopeKey, cached))
            {
                state = cached;
                return true;
            }

            // 磁盘文件被外部改动/删除/损坏：丢弃内存缓存并重新从磁盘校验。
            _memory.TryRemove(scopeKey, out _);
            _stamps.TryRemove(scopeKey, out _);
        }

        state = null;
        if (DirectoryPath == null) return false;

        try
        {
            lock (_ioGate)
            {
                string snapshotPath = SnapshotPath(scopeKey);
                if (!File.Exists(snapshotPath)) return false;

                var loaded = JsonSerializer.Deserialize<SpcWindowState>(
                    File.ReadAllBytes(snapshotPath), JsonOptions);
                if (loaded == null) return false;

                loaded.Records ??= new List<SpcRecordProjection>();
                loaded.RebuildIndex();
                if (!IsStructurallyValid(loaded, scopeKey)) return false;

                string journalPath = JournalPath(scopeKey);
                if (File.Exists(journalPath))
                {
                    var added = new List<SpcRecordProjection>();
                    int expectedCount = loaded.DatabaseRecordCount;
                    foreach (string line in File.ReadLines(journalPath, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var entry = JsonSerializer.Deserialize<JournalEntry>(line, JsonOptions);
                        if (entry == null || entry.SchemaVersion != SpcWindowState.CurrentSchemaVersion)
                            return false;
                        if (entry.Records != null) added.AddRange(entry.Records);
                        expectedCount = entry.DatabaseRecordCount;
                    }

                    loaded.Append(added);
                    if (loaded.Records.Count != expectedCount) return false;
                    loaded.RebuildIndex();
                    if (!IsStructurallyValid(loaded, scopeKey)) return false;
                }

                state = loaded;
                _memory[scopeKey] = loaded;
                _stamps[scopeKey] = BuildStamp(scopeKey);
                return true;
            }
        }
        catch (Exception)
        {
            // 缓存损坏（JSON 截断、字段非法等）不能影响主流程：清掉损坏文件后触发重建。
            Invalidate(scopeKey);
            return false;
        }
    }

    public void Save(string scopeKey, SpcWindowState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _memory[scopeKey] = state;
        if (DirectoryPath == null) return;

        try
        {
            lock (_ioGate)
            {
                Directory.CreateDirectory(DirectoryPath);
                string snapshotPath = SnapshotPath(scopeKey);
                string tempPath = snapshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
                File.WriteAllBytes(tempPath, bytes);
                File.Move(tempPath, snapshotPath, overwrite: true);
                string journalPath = JournalPath(scopeKey);
                if (File.Exists(journalPath)) File.Delete(journalPath);
                _stamps[scopeKey] = BuildStamp(scopeKey);
            }
        }
        catch (Exception)
        {
            // 写缓存失败不影响已计算的结果；下次扫描会回落到重建路径。
            _stamps.TryRemove(scopeKey, out _);
        }
    }

    public void Append(string scopeKey, SpcWindowState state, IReadOnlyList<SpcRecordProjection> added)
    {
        if (added == null || added.Count == 0) return;
        _memory[scopeKey] = state;
        if (DirectoryPath == null) return;

        try
        {
            lock (_ioGate)
            {
                string snapshotPath = SnapshotPath(scopeKey);
                if (!File.Exists(snapshotPath))
                {
                    Save(scopeKey, state);
                    return;
                }

                Directory.CreateDirectory(DirectoryPath);
                var entry = new JournalEntry(
                    SpcWindowState.CurrentSchemaVersion,
                    state.DatabaseRecordCount,
                    added.ToList());
                string line = JsonSerializer.Serialize(entry, JsonOptions) + "\n";
                File.AppendAllText(JournalPath(scopeKey), line, new UTF8Encoding(false));
                _stamps[scopeKey] = BuildStamp(scopeKey);
            }
        }
        catch (Exception)
        {
            _stamps.TryRemove(scopeKey, out _);
        }
    }

    public void Invalidate(string scopeKey)
    {
        _memory.TryRemove(scopeKey, out _);
        _stamps.TryRemove(scopeKey, out _);
        if (DirectoryPath == null) return;

        try
        {
            lock (_ioGate)
            {
                string snapshotPath = SnapshotPath(scopeKey);
                string journalPath = JournalPath(scopeKey);
                if (File.Exists(snapshotPath)) File.Delete(snapshotPath);
                if (File.Exists(journalPath)) File.Delete(journalPath);
            }
        }
        catch (Exception)
        {
            // 清理损坏缓存失败不阻塞重建
        }
    }

    public void ClearMemory() => _memory.Clear();

    private bool IsStructurallyValid(SpcWindowState state, string scopeKey)
    {
        if (state.SchemaVersion != SpcWindowState.CurrentSchemaVersion) return false;
        if (!string.Equals(state.ScopeKey, scopeKey, StringComparison.Ordinal)) return false;
        if (state.DatabaseRecordCount != state.Records.Count) return false;
        if (string.IsNullOrEmpty(state.AnalyzerVersion)) return false;
        return state.IsSortedAndUnique();
    }

    private bool MatchesDiskStamp(string scopeKey, SpcWindowState cached)
    {
        if (!_stamps.TryGetValue(scopeKey, out var expected)) return false;
        try
        {
            var snapshot = new FileInfo(SnapshotPath(scopeKey));
            if (!snapshot.Exists) return false;
            long journalLength = File.Exists(JournalPath(scopeKey))
                ? new FileInfo(JournalPath(scopeKey)).Length
                : 0;
            return snapshot.Length == expected.SnapshotLength
                   && snapshot.LastWriteTimeUtc == expected.SnapshotWriteUtc
                   && journalLength == expected.JournalLength;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private CacheStamp BuildStamp(string scopeKey)
    {
        var snapshot = new FileInfo(SnapshotPath(scopeKey));
        long journalLength = File.Exists(JournalPath(scopeKey))
            ? new FileInfo(JournalPath(scopeKey)).Length
            : 0;
        return new CacheStamp(snapshot.Length, snapshot.LastWriteTimeUtc, journalLength);
    }

    private string SnapshotPath(string scopeKey)
        => Path.Combine(DirectoryPath!, Hash(scopeKey) + ".state.json");

    private string JournalPath(string scopeKey)
        => Path.Combine(DirectoryPath!, Hash(scopeKey) + ".journal.ndjson");

    private static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..32];

    private sealed record CacheStamp(long SnapshotLength, DateTime SnapshotWriteUtc, long JournalLength);

    private sealed record JournalEntry(
        int SchemaVersion,
        int DatabaseRecordCount,
        List<SpcRecordProjection>? Records);
}
