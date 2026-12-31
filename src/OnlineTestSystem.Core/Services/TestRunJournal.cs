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
/// 一条测试运行的 Journal 元数据。目录布局（RecId/manifest.json + result.json + raw.json）下
/// manifest 只保存状态、记录编号、版本和完整性信息；ResultJson/RawRunDataJson 仅用于兼容旧格式文件。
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

    /// <summary>Journal 文件版本（目录布局为 2；旧单文件条目为 1/0）。</summary>
    public int FileVersion { get; set; } = 1;

    /// <summary>result.json 完整性信息。</summary>
    public long ResultBytes { get; set; }
    public string? ResultSha256 { get; set; }

    /// <summary>raw.json 完整性信息。</summary>
    public long RawBytes { get; set; }
    public string? RawSha256 { get; set; }

    /// <summary>旧版单文件 Journal 的 TestRecord JSON 快照；新目录布局写 manifest 时为空。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResultJson { get; set; }

    /// <summary>旧版单文件 Journal 的原始运行数据 JSON 快照；新目录布局写 manifest 时为空。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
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

    /// <summary>流式把原始数据写入 raw.json、主记录写入 result.json，最后提交 ResultPending manifest。</summary>
    Task MarkResultPendingAsync(TestRecord record, TestRunData runData, CancellationToken ct = default);

    Task MarkCompletedAsync(string recId, CancellationToken ct = default);

    Task MarkAbortedAsync(string recId, string reason, CancellationToken ct = default);

    IReadOnlyList<TestRunJournalEntry> GetUnfinished();

    /// <summary>原始数据文件路径（Journal 目录下的 raw.json；旧格式回退到单文件路径）。</summary>
    string GetEntryPath(string recId);
}

/// <summary>
/// 文件型 TestRunJournal。每条运行一个目录（RecId）：
/// manifest.json（状态/版本/完整性信息）、result.json（主记录）、raw.json（原始采样数据）。
/// 写入过程采用流式序列化（JsonSerializer.SerializeAsync）避免创建多份完整 JSON 字符串；
/// 所有文件先写临时文件再原子改名，提交顺序确保「manifest=ResultPending」只在 raw/result 完整后提交。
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

    /// <summary>与 manifest/result 文件一致的序列化选项（枚举为字符串）。</summary>
    public static JsonSerializerOptions SerializerOptions => JsonOptions;

    /// <summary>读取一份旧版单文件 Journal 条目。</summary>
    public static TestRunJournalEntry? ReadEntryFile(string path)
    {
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<TestRunJournalEntry>(json, JsonOptions);
    }

    /// <summary>读取旧格式/兜底条目并写为新目录布局（兼容历史调用）。</summary>
    public async Task<string> WriteEntryFromLegacyAsync(
        string entryDirectory, TestRunJournalEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.RecId))
            throw new ArgumentException("Journal entry requires RecId.", nameof(entry));
        TestRunJournalEntry snapshot = Clone(entry);
        string path = await JournalFileStore.WritePendingFromJsonAsync(
            entryDirectory, snapshot, snapshot.ResultJson, snapshot.RawRunDataJson, ct).ConfigureAwait(false);
        lock (_gate) _entries[snapshot.RecId] = snapshot;
        return path;
    }

    public string GetEntryDirectory(string recId) => Path.Combine(DirectoryPath, recId);

    public string GetResultPath(string recId) => JournalFileStore.ResultPath(GetEntryDirectory(recId));

    public string GetEntryPath(string recId)
    {
        string dir = GetEntryDirectory(recId);
        string raw = JournalFileStore.RawPath(dir);
        if (File.Exists(raw) || Directory.Exists(dir)) return raw;
        string legacy = LegacyPath(recId);
        return File.Exists(legacy) ? legacy : raw;
    }

    public Task<TestRunJournalEntry?> ReadManifestAsync(string recId)
        => Task.FromResult(JournalFileStore.TryReadManifest(GetEntryDirectory(recId)));

    public async Task<TestRecord?> ReadResultAsync(string recId, CancellationToken ct = default)
    {
        string path = GetResultPath(recId);
        if (File.Exists(path))
            return await JournalFileStore.ReadResultAsync(path, ct).ConfigureAwait(false);
        string? legacy = LegacyPath(recId);
        if (!File.Exists(legacy)) return null;
        try
        {
            string? json = JsonSerializer.Deserialize<TestRunJournalEntry>(
                File.ReadAllText(legacy), JsonOptions)?.ResultJson;
            return json == null ? null : JsonSerializer.Deserialize<TestRecord>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<TestRunData?> ReadRawRunDataAsync(string recId, CancellationToken ct = default)
    {
        string rawPath = JournalFileStore.RawPath(GetEntryDirectory(recId));
        if (File.Exists(rawPath))
            return await JournalFileStore.ReadRawDataAsync(rawPath, ct).ConfigureAwait(false);
        string legacy = LegacyPath(recId);
        if (!File.Exists(legacy)) return null;
        try
        {
            string? json = JsonSerializer.Deserialize<TestRunJournalEntry>(
                File.ReadAllText(legacy), JsonOptions)?.RawRunDataJson;
            return json == null
                ? null
                : JsonSerializer.Deserialize<TestRunData>(json, TestRunArchiveStore.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task BeginAsync(TestRunJournalEntry entry, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entry.RecId))
            throw new ArgumentException("TestRunJournalEntry.RecId is required.", nameof(entry));

        entry.State = TestRunJournalState.Running;
        entry.FileVersion = JournalFileStore.CurrentFileVersion;
        entry.UpdatedAt = DateTime.Now;
        if (entry.StartedAt == default) entry.StartedAt = DateTime.Now;
        if (entry.ProcessId == 0) entry.ProcessId = Environment.ProcessId;
        if (string.IsNullOrWhiteSpace(entry.AppVersion))
            entry.AppVersion = typeof(TestRunJournal).Assembly.GetName().Version?.ToString() ?? string.Empty;

        TestRunJournalEntry snapshot = Clone(entry);
        await JournalFileStore.WriteManifestAsync(
            GetEntryDirectory(entry.RecId), snapshot, ct).ConfigureAwait(false);

        lock (_gate)
        {
            PruneTerminalEntries(TimeSpan.FromDays(7));
            _entries[entry.RecId] = snapshot;
        }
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

        try
        {
            await JournalFileStore.WriteManifestAsync(
                GetEntryDirectory(recId), snapshot, ct).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    public Task MarkResultPendingAsync(TestRecord record, string? rawRunDataJson = null, CancellationToken ct = default)
        => MarkResultPendingCoreAsync(record, runData: null, rawRunDataJson, ct);

    public Task MarkResultPendingAsync(TestRecord record, TestRunData runData, CancellationToken ct = default)
        => MarkResultPendingCoreAsync(record, runData, rawRunDataJson: null, ct);

    private async Task MarkResultPendingCoreAsync(
        TestRecord record,
        TestRunData? runData,
        string? rawRunDataJson,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(record.RecId))
            throw new ArgumentException("TestRecord.RecId is required.", nameof(record));

        TestRunJournalEntry snapshot;
        lock (_gate)
        {
            if (!_entries.TryGetValue(record.RecId, out var entry))
            {
                entry = NewEntry(record.RecId);
            }
            entry.ModelName = string.IsNullOrWhiteSpace(record.ModelName) ? entry.ModelName : record.ModelName;
            entry.Sn = record.Sn;
            snapshot = Clone(entry);
        }

        string directory = GetEntryDirectory(record.RecId);
        // 写临时 raw/result → 校验完整 → 原子改名 → 最后提交 ResultPending manifest。
        await JournalFileStore.WriteResultPendingAsync(
            directory, snapshot, record, runData, rawRunDataJson, ct).ConfigureAwait(false);

        lock (_gate)
            _entries[record.RecId] = snapshot;
    }

    public Task MarkCompletedAsync(string recId, CancellationToken ct = default)
    {
        lock (_gate)
            _entries.Remove(recId);
        JournalFileStore.TryDeleteDirectory(GetEntryDirectory(recId));
        JournalFileStore.TryDeleteFile(LegacyPath(recId));
        return Task.CompletedTask;
    }

    public async Task MarkAbortedAsync(string recId, string reason, CancellationToken ct = default)
    {
        TestRunJournalEntry? snapshot;
        bool hasDirectory;
        lock (_gate)
        {
            if (!_entries.TryGetValue(recId, out var entry)) return;
            entry.State = TestRunJournalState.Aborted;
            entry.AbortReason = reason;
            entry.UpdatedAt = DateTime.Now;
            snapshot = Clone(entry);
            hasDirectory = Directory.Exists(GetEntryDirectory(recId));
        }

        try
        {
            if (hasDirectory)
                await JournalFileStore.WriteManifestAsync(
                    GetEntryDirectory(recId), snapshot, ct).ConfigureAwait(false);
            else
                await WriteLegacyAtomicAsync(recId, snapshot, ct).ConfigureAwait(false);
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

        // 新目录布局：每个 RecId 一个目录，读 manifest.json；损坏/空目录忽略不阻塞启动。
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(DirectoryPath))
            {
                TestRunJournalEntry? entry = JournalFileStore.TryReadManifest(directory);
                if (entry == null || string.IsNullOrWhiteSpace(entry.RecId)) continue;
                lock (_gate)
                    _entries[entry.RecId] = entry;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        // 旧版单文件格式兼容：*.journal.json。
        try
        {
            foreach (string file in Directory.EnumerateFiles(DirectoryPath, "*.journal.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<TestRunJournalEntry>(File.ReadAllText(file), JsonOptions);
                    if (entry == null || string.IsNullOrWhiteSpace(entry.RecId)) continue;
                    lock (_gate)
                    {
                        if (!_entries.ContainsKey(entry.RecId))
                            _entries[entry.RecId] = entry;
                    }
                }
                catch
                {
                    // 损坏的旧 Journal 保留原文件供排障，不阻塞启动。
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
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
            JournalFileStore.TryDeleteDirectory(GetEntryDirectory(pair.Key));
            JournalFileStore.TryDeleteFile(LegacyPath(pair.Key));
        }
    }

    private async Task WriteLegacyAtomicAsync(string recId, TestRunJournalEntry entry, CancellationToken ct)
    {
        Directory.CreateDirectory(DirectoryPath);
        string target = LegacyPath(recId);
        string temp = Path.Combine(DirectoryPath, $".{recId}.{Guid.NewGuid():N}.tmp");
        try
        {
            string json = JsonSerializer.Serialize(entry, JsonOptions);
            await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            JournalFileStore.TryDeleteFile(temp);
            throw;
        }
    }

    private static TestRunJournalEntry NewEntry(string recId) => new()
    {
        RecId = recId,
        StartedAt = DateTime.Now,
        ProcessId = Environment.ProcessId,
        AppVersion = typeof(TestRunJournal).Assembly.GetName().Version?.ToString() ?? string.Empty
    };

    private string LegacyPath(string recId) => Path.Combine(DirectoryPath, recId + ".journal.json");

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
        FileVersion = entry.FileVersion,
        ResultBytes = entry.ResultBytes,
        ResultSha256 = entry.ResultSha256,
        RawBytes = entry.RawBytes,
        RawSha256 = entry.RawSha256,
        ResultJson = entry.ResultJson,
        RawRunDataJson = entry.RawRunDataJson,
        AbortReason = entry.AbortReason,
        ProcessId = entry.ProcessId,
        AppVersion = entry.AppVersion
    };
}
