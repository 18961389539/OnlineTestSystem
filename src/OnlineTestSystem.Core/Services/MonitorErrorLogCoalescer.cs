namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 监控循环的错误日志合并器：同一类错误在窗口内只输出一次，窗口到期输出累计次数，
/// 恢复时输出一条带失败次数与时长的恢复日志。用于避免串口持续掉线时每拍刷屏。
/// </summary>
public sealed class MonitorErrorLogCoalescer
{
    private readonly object _gate = new();
    private readonly Action<string> _sink;
    private readonly TimeSpan _repeatWindow;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public MonitorErrorLogCoalescer(Action<string> sink, int repeatWindowMs = 30000)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _repeatWindow = TimeSpan.FromMilliseconds(Math.Clamp(repeatWindowMs, 1000, 300000));
    }

    /// <summary>记录一次错误；同一 key 的重复错误在窗口内被合并。</summary>
    public void Report(string key, string message, DateTimeOffset now)
    {
        string? emit = null;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out Entry? entry))
            {
                entry.Count++;
                if (now - entry.LastEmittedAt >= _repeatWindow)
                {
                    int suppressed = entry.Count - entry.LastEmittedCount;
                    emit = $"{entry.Message} (repeated {entry.Count} times in {(now - entry.FirstAt).TotalSeconds:0.#}s; {suppressed} suppressed)";
                    entry.LastEmittedAt = now;
                    entry.LastEmittedCount = entry.Count;
                }
            }
            else
            {
                if (_entries.Count >= 16)
                {
                    // 防止调用方传入无限 key 撑大内存；正常只有电表/环境/监控循环三类。
                    _entries.Clear();
                }
                _entries[key] = new Entry
                {
                    Message = message,
                    FirstAt = now,
                    LastEmittedAt = now,
                    Count = 1,
                    LastEmittedCount = 1
                };
                emit = message;
            }
        }
        if (emit != null) _sink(emit);
    }

    /// <summary>通信恢复：若该 key 正处于错误中，输出一次恢复日志并清除合并状态。</summary>
    public void Recover(string key, string recoveryMessage, DateTimeOffset now)
    {
        string? emit = null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out Entry? entry)) return;
            emit = $"{recoveryMessage} (failures={entry.Count}, duration={(now - entry.FirstAt).TotalSeconds:0.#}s)";
            _entries.Remove(key);
        }
        if (emit != null) _sink(emit);
    }

    /// <summary>停止监控或切换错误类型前，把窗口内尚未输出的重复次数折叠成一条摘要。</summary>
    public void Flush()
    {
        List<string> emits = new();
        lock (_gate)
        {
            foreach (Entry entry in _entries.Values)
            {
                int unreported = entry.Count - entry.LastEmittedCount;
                if (unreported <= 0) continue;
                emits.Add($"{entry.Message} (still failing: {entry.Count} attempts, {unreported} suppressed)");
            }
            _entries.Clear();
        }
        foreach (string message in emits) _sink(message);
    }

    private sealed class Entry
    {
        public string Message = string.Empty;
        public DateTimeOffset FirstAt;
        public DateTimeOffset LastEmittedAt;
        public int Count;
        public int LastEmittedCount;
    }
}
