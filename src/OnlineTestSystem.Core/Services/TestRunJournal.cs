using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>运行 Journal 的状态。Running 表示测量尚未结束；ResultPending 表示测量完成但结果尚未确认落库。</summary>
public enum TestRunJournalState
{
    Running,
    ResultPending,
    Completed,
    Aborted
}

/// <summary>
/// 一条测试运行的 Journal。它不是正式结果，只用于断电/强杀后的恢复对账：
/// · Running = 测量中，重启后只能提示「有未完成测试」，绝不自动复位或重走设备动作；
/// · ResultPending = 测量已完成，ResultJson 中保存完整 TestRecord 快照，重启后可重新补存；
/// · Completed / Aborted = 已收口，不再参与恢复。
/// </summary>
public sealed class TestRunJournalEntry
{
    public string RecId { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string Sn { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public TestRunJournalState State { get; set; } = TestRunJournalState.Running;
    public int StepIndex { get; set; }
    public int TotalSteps { get; set; }
    public string StepMessage { get; set; } = string.Empty;

    /// <summary>测量完成时的 TestRecord JSON 快照；只在 ResultPending 状态有效。</summary>
    public string? ResultJson { get; set; }

    /// <summary>
    /// 测量完成时的原始运行数据（TestRunData）JSON 快照；归档写盘与样本入表走后台队列，
    /// 这份快照是崩溃兜底：后台尚未完成时进程退出，下次启动由恢复流程重放原始数据。
    /// </summary>
    public string? RawRunDataJson { get; set; }

    public string? AbortReason { get; set; }
    public int ProcessId { get; set; }
    public string AppVersion { get; set; } = string.Empty;
}

/// <summary>
/// 测试运行 Journal 的写入端口。放在 Core 层，TestEngine 只依赖接口，
/// 不把文件系统/数据库细节带进测试序列。
/// </summary>
public interface ITestRunJournal
{
    Task BeginAsync(TestRunJournalEntry entry, CancellationToken ct = default);

    Task UpdateProgressAsync(string recId, int stepIndex, int totalSteps, string stepMessage, CancellationToken ct = default);

    Task MarkResultPendingAsync(TestRecord record, string? rawRunDataJson = null, CancellationToken ct = default);

    Task MarkCompletedAsync(string recId, CancellationToken ct = default);

    Task MarkAbortedAsync(string recId, string reason, CancellationToken ct = default);

    IReadOnlyList<TestRunJournalEntry> GetUnfinished();
}

/// <summary>
/// 文件型 TestRunJournal。一条运行一个 JSON 文件，文件名即 RecId；
/// 写入采用「临时文件 + 原子改名」，断电时不会留下半截 JSON。
///
/// 为什么不写数据库：数据库本身可能正是故障点，Journal 必须落在独立的本地文件里，
/// 才能覆盖「测量结束 → 数据库不可用 → 进程崩溃」这一整段空窗。
/// </summary>
public sealed class TestRunJournal : ITestRunJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, TestRunJournalEntry> _entries = new(StringComparer.Ordinal);

    public TestRunJournal(string? directory = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "TestRunJournal")
            : directory;
        LoadExisting();
    }

    public string DirectoryPath { get; }

    public async Task BeginAsync(TestRunJournalEntry entry, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entry.RecId))
            throw new ArgumentException("TestRunJournalEntry.RecId is required.", nameof(entry));

        entry.State = TestRunJournalState.Running;
        entry.UpdatedAt = DateTime.Now;
        if (entry.StartedAt == default) entry.StartedAt = DateTime.Now;
        if (entry.ProcessId == 0) entry.ProcessId = Environment.ProcessId;
        if (string.IsNullOrWhiteSpace(entry.AppVersion))
            entry.AppVersion = typeof(TestRunJournal).Assembly.GetName().Version?.ToString() ?? string.Empty;

        lock (_gate)
        {
            PruneTerminalEntries(TimeSpan.FromDays(7));
            _entries[entry.RecId] = entry;
        }

        await WriteAtomicAsync(entry.RecId, entry, ct);
    }

    public async Task UpdateProgressAsync(string recId, int stepIndex, int totalSteps, string stepMessage, CancellationToken ct = default)
    {
        TestRunJournalEntry? snapshot;
        lock (_gate)
        {
            if (!_entries.TryGetValue(recId, out var entry) || entry.State != TestRunJournalState.Running)
                return;
            entry.StepIndex = stepIndex;
            entry.TotalSteps = totalSteps;
            entry.StepMessage = stepMessage;
            entry.UpdatedAt = DateTime.Now;
            snapshot = Clone(entry);
        }

        await WriteAtomicAsync(recId, snapshot, ct);
    }

    public async Task MarkResultPendingAsync(TestRecord record, string? rawRunDataJson = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(record.RecId))
            throw new ArgumentException("TestRecord.RecId is required.", nameof(record));

        TestRunJournalEntry snapshot;
        lock (_gate)
        {
            if (!_entries.TryGetValue(record.RecId, out var entry))
            {
                entry = new TestRunJournalEntry
                {
                    RecId = record.RecId,
                    StartedAt = DateTime.Now,
                    ProcessId = Environment.ProcessId,
                    AppVersion = typeof(TestRunJournal).Assembly.GetName().Version?.ToString() ?? string.Empty
                };
                _entries[record.RecId] = entry;
            }

            entry.ModelName = string.IsNullOrWhiteSpace(record.ModelName) ? entry.ModelName : record.ModelName;
            entry.Sn = record.Sn;
            entry.State = TestRunJournalState.ResultPending;
            entry.ResultJson = JsonSerializer.Serialize(record, JsonOptions);
            entry.RawRunDataJson = rawRunDataJson ?? entry.RawRunDataJson;
            entry.UpdatedAt = DateTime.Now;
            snapshot = Clone(entry);
        }

        await WriteAtomicAsync(record.RecId, snapshot, ct);
    }

    public Task MarkCompletedAsync(string recId, CancellationToken ct = default)
    {
        lock (_gate)
            _entries.Remove(recId);
        TryDelete(PathFor(recId));
        return Task.CompletedTask;
    }

    public async Task MarkAbortedAsync(string recId, string reason, CancellationToken ct = default)
    {
        TestRunJournalEntry? snapshot;
        lock (_gate)
        {
            if (!_entries.TryGetValue(recId, out var entry)) return;
            entry.State = TestRunJournalState.Aborted;
            entry.AbortReason = reason;
            entry.UpdatedAt = DateTime.Now;
            snapshot = Clone(entry);
        }

        try
        {
            await WriteAtomicAsync(recId, snapshot, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 中止路径不能再因为 Journal 写失败而卡住设备复位；内存状态已标记为 Aborted。
        }
    }

    /// <summary>尚未收口的运行：Running（未完成测量）+ ResultPending（已测量未确认落库）。</summary>
    public IReadOnlyList<TestRunJournalEntry> GetUnfinished()
    {
        lock (_gate)
        {
            return _entries.Values
                .Where(x => x.State is TestRunJournalState.Running or TestRunJournalState.ResultPending)
                .OrderBy(x => x.StartedAt)
                .Select(Clone)
                .ToList();
        }
    }

    private void LoadExisting()
    {
        if (!Directory.Exists(DirectoryPath)) return;

        foreach (string file in Directory.EnumerateFiles(DirectoryPath, "*.journal.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var entry = JsonSerializer.Deserialize<TestRunJournalEntry>(File.ReadAllText(file), JsonOptions);
                if (entry == null || string.IsNullOrWhiteSpace(entry.RecId)) continue;
                lock (_gate)
                    _entries[entry.RecId] = entry;
            }
            catch
            {
                // 损坏的 Journal 保留原文件供排障，不阻塞启动；补存主链路不依赖它。
            }
        }
    }

    private void PruneTerminalEntries(TimeSpan retention)
    {
        DateTime cutoff = DateTime.Now - retention;
        foreach (var pair in _entries
                     .Where(x => x.Value.State is TestRunJournalState.Completed or TestRunJournalState.Aborted
                                 && x.Value.UpdatedAt < cutoff)
                     .ToList())
        {
            _entries.Remove(pair.Key);
            TryDelete(PathFor(pair.Key));
        }
    }

    private async Task WriteAtomicAsync(string recId, TestRunJournalEntry entry, CancellationToken ct)
    {
        Directory.CreateDirectory(DirectoryPath);
        string target = PathFor(recId);
        string temp = Path.Combine(DirectoryPath, $".{recId}.{Guid.NewGuid():N}.tmp");
        string json = JsonSerializer.Serialize(entry, JsonOptions);
        await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct);
        File.Move(temp, target, overwrite: true);
    }

    private string PathFor(string recId) => Path.Combine(DirectoryPath, recId + ".journal.json");

    private static TestRunJournalEntry Clone(TestRunJournalEntry entry) => new()
    {
        RecId = entry.RecId,
        ModelName = entry.ModelName,
        Sn = entry.Sn,
        StartedAt = entry.StartedAt,
        UpdatedAt = entry.UpdatedAt,
        State = entry.State,
        StepIndex = entry.StepIndex,
        TotalSteps = entry.TotalSteps,
        StepMessage = entry.StepMessage,
        ResultJson = entry.ResultJson,
        RawRunDataJson = entry.RawRunDataJson,
        AbortReason = entry.AbortReason,
        ProcessId = entry.ProcessId,
        AppVersion = entry.AppVersion
    };

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 文件被占用时下次启动再处理
        }
    }
}