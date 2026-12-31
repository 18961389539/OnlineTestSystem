using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace OnlineTestSystem.Core.Services;

/// <summary>队列中只传递的轻量任务描述；完整原始数据始终从已经可靠落盘的文件读取。</summary>
public sealed record RawDataJob(string RecId, string JournalPath, DateTime CreatedAt);

/// <summary>原始数据后台队列拥堵等级。</summary>
public enum RawDataBacklogLevel
{
    /// <summary>0~4：正常运行。</summary>
    Normal = 0,
    /// <summary>5~8：记录性能告警。</summary>
    Warning = 1,
    /// <summary>9~15：暂缓非必要统计任务。</summary>
    DeferNonEssential = 2,
    /// <summary>达到容量：已可靠落盘的任务转入磁盘待处理。</summary>
    Full = 3
}

/// <summary>
/// 原始运行数据的后台持久化队列（有界、单消费者）。
/// <list type="bullet">
/// <item>队列只保存 <see cref="RawDataJob"/>（RecId + 已落盘文件路径），不再持有 TestRunData / 原始 JSON / 闭包；</item>
/// <item>容量 16 的有界 Channel，满时把任务描述原子写入磁盘待处理目录（不丢弃任何生产数据）；</item>
/// <item>磁盘待处理优先于内存队列消费，避免溢出队列被持续新增的任务饿死；</item>
/// <item>失败时做少量短重试，仍失败则保留 Journal/原始文件等待下次启动恢复；</item>
/// <item>关闭时把未完成任务写回磁盘待处理并在属性中列出，重启后自动继续。</item>
/// </list>
/// </summary>
public sealed class TestRunRawDataQueue : IAsyncDisposable
{
    public const int DefaultCapacity = 16;
    public const int WarningThreshold = 5;
    public const int DeferNonEssentialThreshold = 9;

    private const int MaxAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(150);
    private static readonly JsonSerializerOptions JobJsonOptions = new() { WriteIndented = false };

    private readonly Func<RawDataJob, CancellationToken, Task> _worker;
    private readonly Action<string>? _log;
    private readonly Action<RawDataJob, Exception>? _onPersistentFailure;
    private readonly string _spoolDirectory;
    private readonly int _capacity;
    private readonly TimeSpan _shutdownGrace;
    private readonly Channel<RawDataJob> _channel;
    private readonly SemaphoreSlim _workSignal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pump;
    private readonly object _stateGate = new();
    private readonly ConcurrentQueue<RawDataJob> _channelMirror = new();

    private long _pending;
    private long _enqueued;
    private long _completed;
    private long _spilled;
    private long _rejected;
    private long _spillWriteFailures;
    private long _spoolSequence;
    private int _maxBacklog;
    private int _pressure;
    private volatile RawDataJob? _activeJob;
    private volatile bool _disposed;
    private TaskCompletionSource _drained = NewSignal();
    private IReadOnlyList<RawDataJob> _unfinished = Array.Empty<RawDataJob>();

    public TestRunRawDataQueue(
        Func<RawDataJob, CancellationToken, Task> worker,
        Action<string>? log = null,
        int capacity = DefaultCapacity,
        string? spoolDirectory = null,
        TimeSpan? shutdownGrace = null,
        Action<RawDataJob, Exception>? onPersistentFailure = null)
    {
        ArgumentNullException.ThrowIfNull(worker);
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));

        _worker = worker;
        _log = log;
        _onPersistentFailure = onPersistentFailure;
        _capacity = capacity;
        _spoolDirectory = string.IsNullOrWhiteSpace(spoolDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "RawDataQueue")
            : spoolDirectory;
        _shutdownGrace = shutdownGrace ?? TimeSpan.FromSeconds(5);

        _channel = Channel.CreateBounded<RawDataJob>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        // 上次进程关闭时留在磁盘上的待处理任务：计入积压并在启动后继续消费。
        int initialSpill = CountSpoolFiles();
        if (initialSpill > 0)
        {
            _pending = initialSpill;
            TrackMaxBacklog(initialSpill);
            _pressure = (int)LevelOf(initialSpill);
        }

        _pump = Task.Run(PumpAsync);
    }

    public string SpoolDirectory => _spoolDirectory;
    public int Capacity => _capacity;
    public int PendingCount => (int)Math.Max(0, Interlocked.Read(ref _pending));
    public int InMemoryQueuedCount => _channelMirror.Count;
    public int SpilledJobCount => CountSpoolFiles();
    public long EnqueuedCount => Interlocked.Read(ref _enqueued);
    public long CompletedCount => Interlocked.Read(ref _completed);
    public long SpilledTotal => Interlocked.Read(ref _spilled);
    public long RejectedTotal => Interlocked.Read(ref _rejected);
    public long SpillWriteFailures => Interlocked.Read(ref _spillWriteFailures);
    public int MaxBacklog => Volatile.Read(ref _maxBacklog);
    public RawDataBacklogLevel BacklogLevel => (RawDataBacklogLevel)Volatile.Read(ref _pressure);
    public bool ShouldDeferNonEssentialTasks => Volatile.Read(ref _pressure) >= (int)RawDataBacklogLevel.DeferNonEssential;
    public IReadOnlyList<RawDataJob> UnfinishedJobs => _unfinished;

    /// <summary>
    /// 非阻塞入队：内存队列有空位直接写入；满时把任务描述原子写入磁盘待处理目录。
    /// 返回 false 表示队列已满且磁盘也不可写（原始数据文件保留，等待恢复/人工处理）。
    /// </summary>
    public bool TryEnqueue(RawDataJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(job.RecId) || string.IsNullOrWhiteSpace(job.JournalPath))
            throw new ArgumentException("RawDataJob requires RecId and JournalPath.", nameof(job));

        if (_disposed)
        {
            Interlocked.Increment(ref _rejected);
            return false;
        }

        long pending = Interlocked.Increment(ref _pending);
        bool accepted;
        if (!_disposed && _channel.Writer.TryWrite(job))
        {
            _channelMirror.Enqueue(job);
            Interlocked.Increment(ref _enqueued);
            accepted = true;
        }
        else if (!_disposed && TrySpoolJob(job))
        {
            Interlocked.Increment(ref _enqueued);
            Interlocked.Increment(ref _spilled);
            accepted = true;
        }
        else
        {
            long remaining = Interlocked.Decrement(ref _pending);
            Interlocked.Increment(ref _rejected);
            UpdateBacklog(Math.Max(0, remaining));
            return false;
        }

        TrackMaxBacklog(pending);
        UpdateBacklog(pending);
        ReleaseWorkSignal();
        return accepted;
    }

    /// <summary>等待当前已接收的全部任务处理结束（含重试与磁盘待处理）。</summary>
    public async Task DrainAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task wait;
            lock (_stateGate)
            {
                if (Volatile.Read(ref _pending) <= 0) return;
                if (_drained.Task.IsCompleted) _drained = NewSignal();
                wait = _drained.Task;
            }
            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>当前尚未完成的任务（正在执行 + 内存队列 + 磁盘待处理），用于关闭/诊断。</summary>
    public IReadOnlyList<RawDataJob> GetPendingJobs()
    {
        var jobs = new List<RawDataJob>();
        if (_activeJob is { } active) jobs.Add(active);
        jobs.AddRange(_channelMirror.ToArray());
        jobs.AddRange(ReadSpilledJobs(deleteAfterRead: false, out _));
        return jobs
            .GroupBy(x => x.RecId, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    private async Task PumpAsync()
    {
        try
        {
            while (true)
            {
                if (_cts.IsCancellationRequested) break;

                // 磁盘待处理优先：避免持续到达的新任务把溢出积压永远压在磁盘上。
                RawDataJob? spilled = TakeNextSpilledJob(out bool consumedSpillSlot);
                if (consumedSpillSlot)
                {
                    if (spilled != null)
                        await ProcessJobAsync(spilled).ConfigureAwait(false);
                    else
                        CompleteJob(); // 清理损坏/过期的任务描述文件，同步扣减计数
                    continue;
                }

                if (_channel.Reader.TryRead(out RawDataJob? queued))
                {
                    _channelMirror.TryDequeue(out _);
                    await ProcessJobAsync(queued).ConfigureAwait(false);
                    continue;
                }

                if (_disposed && CountSpoolFiles() == 0)
                    break;

                try
                {
                    await _workSignal.WaitAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[RawData] Background queue pump stopped unexpectedly: {ex.Message}");
        }
    }

    private async Task ProcessJobAsync(RawDataJob job)
    {
        _activeJob = job;
        bool accounted = true;
        try
        {
            int attempt = 0;
            while (true)
            {
                attempt++;
                _cts.Token.ThrowIfCancellationRequested();
                try
                {
                    await _worker(job, _cts.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _completed);
                    return;
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (attempt >= MaxAttempts)
                    {
                        _log?.Invoke(
                            $"[RawData] Background persistence failed for {job.RecId} after {attempt} attempt(s); " +
                            $"source file kept for recovery: {ex.Message}");
                        try
                        {
                            _onPersistentFailure?.Invoke(job, ex);
                        }
                        catch (Exception handlerEx)
                        {
                            _log?.Invoke($"[RawData] Persistent failure handler threw: {handlerEx.Message}");
                        }
                        return;
                    }

                    _log?.Invoke(
                        $"[RawData] Background persistence attempt {attempt} failed for {job.RecId}: {ex.Message}");
                    try
                    {
                        await Task.Delay(RetryDelay, _cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                    {
                        throw;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // 关闭超时被取消：任务未完成，由 DisposeAsync 写回磁盘并列入 UnfinishedJobs。
            accounted = false;
        }
        finally
        {
            _activeJob = null;
            if (accounted) CompleteJob();
        }
    }

    private void CompleteJob()
    {
        long remaining = Interlocked.Decrement(ref _pending);
        if (remaining < 0)
        {
            Interlocked.Exchange(ref _pending, 0);
            remaining = 0;
        }
        UpdateBacklog(remaining);
        if (remaining == 0)
        {
            lock (_stateGate)
                _drained.TrySetResult();
        }
    }

    private void UpdateBacklog(long pending)
    {
        RawDataBacklogLevel level = LevelOf(pending);
        int previous = Interlocked.Exchange(ref _pressure, (int)level);
        if (previous == (int)level) return;

        switch (level)
        {
            case RawDataBacklogLevel.Warning:
                _log?.Invoke($"[RawData] Backlog performance warning: {pending} pending job(s).");
                break;
            case RawDataBacklogLevel.DeferNonEssential:
                _log?.Invoke(
                    $"[RawData] Backlog high: {pending} pending job(s); non-essential statistics tasks deferred.");
                break;
            case RawDataBacklogLevel.Full:
                _log?.Invoke(
                    $"[RawData] Backlog reached capacity ({_capacity}); persisted jobs spill to disk pending queue.");
                break;
            case RawDataBacklogLevel.Normal when previous > 0:
                _log?.Invoke($"[RawData] Backlog recovered: {pending} pending job(s).");
                break;
        }
    }

    private RawDataBacklogLevel LevelOf(long pending)
    {
        if (pending >= _capacity) return RawDataBacklogLevel.Full;
        if (pending >= DeferNonEssentialThreshold) return RawDataBacklogLevel.DeferNonEssential;
        if (pending >= WarningThreshold) return RawDataBacklogLevel.Warning;
        return RawDataBacklogLevel.Normal;
    }

    private void TrackMaxBacklog(long pending)
    {
        int candidate = (int)Math.Min(int.MaxValue, Math.Max(0, pending));
        int current = Volatile.Read(ref _maxBacklog);
        while (candidate > current)
        {
            int observed = Interlocked.CompareExchange(ref _maxBacklog, candidate, current);
            if (observed == current) return;
            current = observed;
        }
    }

    private bool TrySpoolJob(RawDataJob job)
    {
        string? temp = null;
        try
        {
            Directory.CreateDirectory(_spoolDirectory);
            long seq = Interlocked.Increment(ref _spoolSequence);
            string fileName = $"{DateTime.UtcNow.Ticks:D19}_{seq:D8}_{SafeFileName(job.RecId)}.job.json";
            string target = Path.Combine(_spoolDirectory, fileName);
            temp = Path.Combine(_spoolDirectory, $".{seq:D8}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, JsonSerializer.Serialize(job, JobJsonOptions), new UTF8Encoding(false));
            File.Move(temp, target);
            return true;
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _spillWriteFailures);
            if (temp != null) RawDataSpoolStore.TryDelete(temp);
            _log?.Invoke($"[RawData] Queue full and disk spool write failed for {job.RecId}: {ex.Message}");
            return false;
        }
    }

    private RawDataJob? TakeNextSpilledJob(out bool consumedSlot)
    {
        consumedSlot = false;
        if (!Directory.Exists(_spoolDirectory)) return null;

        string? file = null;
        try
        {
            foreach (string candidate in Directory.EnumerateFiles(
                         _spoolDirectory, "*.job.json", SearchOption.TopDirectoryOnly))
            {
                if (file == null
                    || string.CompareOrdinal(Path.GetFileName(candidate), Path.GetFileName(file)) < 0)
                {
                    file = candidate;
                }
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        if (file == null) return null;

        consumedSlot = true;
        RawDataJob? job = null;
        try
        {
            job = JsonSerializer.Deserialize<RawDataJob>(File.ReadAllText(file), JobJsonOptions);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[RawData] Corrupt spilled job descriptor {Path.GetFileName(file)}: {ex.Message}");
        }
        RawDataSpoolStore.TryDelete(file);

        if (job == null || string.IsNullOrWhiteSpace(job.RecId) || string.IsNullOrWhiteSpace(job.JournalPath))
            return null;
        if (!File.Exists(job.JournalPath))
        {
            _log?.Invoke($"[RawData] Dropping stale spilled job {job.RecId}: source file no longer exists.");
            return null;
        }
        return job;
    }

    private List<RawDataJob> ReadSpilledJobs(bool deleteAfterRead, out int count)
    {
        var result = new List<RawDataJob>();
        if (!Directory.Exists(_spoolDirectory))
        {
            count = 0;
            return result;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(
                         _spoolDirectory, "*.job.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    RawDataJob? job = JsonSerializer.Deserialize<RawDataJob>(File.ReadAllText(file), JobJsonOptions);
                    if (job != null && !string.IsNullOrWhiteSpace(job.RecId))
                    {
                        result.Add(job);
                        if (deleteAfterRead) RawDataSpoolStore.TryDelete(file);
                    }
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        count = result.Count;
        return result;
    }

    private int CountSpoolFiles()
    {
        if (!Directory.Exists(_spoolDirectory)) return 0;
        try
        {
            return Directory.EnumerateFiles(_spoolDirectory, "*.job.json", SearchOption.TopDirectoryOnly).Count();
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private void ReleaseWorkSignal()
    {
        try
        {
            _workSignal.Release();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private static string SafeFileName(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char ch in value)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_');
        return sb.Length == 0 ? "job" : sb.ToString();
    }

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        ReleaseWorkSignal();

        bool drained;
        try
        {
            await _pump.WaitAsync(_shutdownGrace).ConfigureAwait(false);
            drained = true;
        }
        catch (TimeoutException)
        {
            drained = false;
        }
        catch (OperationCanceledException)
        {
            drained = false;
        }

        RawDataJob? activeAtTimeout = null;
        if (!drained)
        {
            activeAtTimeout = _activeJob;
            _cts.Cancel();
            try
            {
                await _pump.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // 后台任务卡死时由进程退出兜底；磁盘文件保留供恢复。
            }
        }

        var unfinished = new List<RawDataJob>();
        if (!drained && activeAtTimeout != null)
        {
            unfinished.Add(activeAtTimeout);
            TrySpoolJob(activeAtTimeout);
        }

        // 仍在内存队列里的任务写回磁盘待处理，保证重启后继续保存。
        while (_channel.Reader.TryRead(out RawDataJob? remaining))
        {
            _channelMirror.TryDequeue(out _);
            unfinished.Add(remaining);
            if (!TrySpoolJob(remaining))
                _log?.Invoke($"[RawData] Shutdown could not persist queued job descriptor for {remaining.RecId}.");
        }

        // 磁盘上已有的待处理任务也在未完成清单里。
        foreach (RawDataJob job in ReadSpilledJobs(deleteAfterRead: false, out _))
            unfinished.Add(job);

        _unfinished = unfinished
            .GroupBy(x => x.RecId, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

        if (_unfinished.Count > 0)
        {
            Interlocked.Exchange(ref _pending, _unfinished.Count);
            _log?.Invoke(
                $"[RawData] Shutdown: {_unfinished.Count} raw data job(s) unfinished: " +
                $"{string.Join(", ", _unfinished.Select(x => x.RecId))}. Kept on disk for recovery.");
        }
        else
        {
            Interlocked.Exchange(ref _pending, 0);
        }

        lock (_stateGate)
            _drained.TrySetResult();
        _cts.Dispose();
    }
}
