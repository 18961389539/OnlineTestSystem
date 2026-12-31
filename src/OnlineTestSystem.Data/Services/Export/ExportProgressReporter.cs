namespace OnlineTestSystem.Data.Services;

/// <summary>一次导出进度快照：已完成行数、总行数、百分比与可选提示文本。</summary>
public readonly record struct ExportProgressInfo(
    long Completed,
    long Total,
    int Percent,
    string? Message = null);

/// <summary>
/// 导出进度上报器：跨线程安全，按最小间隔合并高频回调，同时始终提供真实已完成行数。
/// </summary>
public sealed class ExportProgressReporter
{
    private readonly Action<ExportProgressInfo>? _sink;
    private readonly long _total;
    private readonly long _intervalMs;
    private long _completed;
    private long _lastTicks = long.MinValue / 2;

    public ExportProgressReporter(
        long total,
        Action<ExportProgressInfo>? sink = null,
        int intervalMs = ExportPolicy.ProgressIntervalMs)
    {
        _total = Math.Max(0, total);
        _sink = sink;
        _intervalMs = Math.Max(0, intervalMs);
    }

    public long Total => _total;

    public long Completed => Interlocked.Read(ref _completed);

    public void Report(long completed, string? message = null, bool force = false)
    {
        Interlocked.Exchange(ref _completed, completed);
        if (_sink == null) return;

        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastTicks);
        bool finished = _total <= 0 || completed >= _total;
        if (!force && !finished && now - last < _intervalMs) return;

        Interlocked.Exchange(ref _lastTicks, now);
        int percent = _total <= 0
            ? 100
            : (int)Math.Clamp(completed * 100 / _total, 0, 100);
        _sink(new ExportProgressInfo(completed, _total, percent, message));
    }

    public void Increment(long delta, string? message = null)
        => Report(Interlocked.Add(ref _completed, delta), message);

    public void Complete(string? message = null)
        => Report(_total, message, force: true);
}
