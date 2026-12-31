using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 原始数据磁盘兜底存储：当 Journal 写入失败（或宿主未配置 Journal）时，
/// 在释放内存前把原始数据/主记录按与 Journal 相同的目录布局（manifest/result/raw）
/// 原子写到独立目录。后台任务只传递文件路径，启动恢复也会扫描这里。
/// </summary>
public sealed class RawDataSpoolStore
{
    public RawDataSpoolStore(string? directory = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "RawDataSpool")
            : directory;
    }

    public string DirectoryPath { get; }

    /// <summary>队列容量满时的待处理任务描述文件目录（只存 RawDataJob，不存原始数据本体）。</summary>
    public string JobsDirectoryPath => Path.Combine(DirectoryPath, "jobs");

    /// <summary>流式落盘兜底条目（原始数据 + 主记录 + manifest），返回 raw.json 文件路径。</summary>
    public async Task<string> WriteRawEntryAsync(
        TestRunJournalEntry manifest, TestRecord record, TestRunData runData, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(manifest.RecId))
            throw new ArgumentException("Raw data spool entry requires RecId.", nameof(manifest));

        string directory = Path.Combine(DirectoryPath, manifest.RecId);
        await JournalFileStore.WriteResultPendingAsync(
            directory, manifest, record, runData, rawJsonString: null, ct).ConfigureAwait(false);
        return JournalFileStore.RawPath(directory);
    }

    /// <summary>从既有 JSON 字符串条目写目录布局（兼容旧调用与测试）。</summary>
    public async Task<string> WriteRawEntryAsync(TestRunJournalEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.RecId))
            throw new ArgumentException("Raw data spool entry requires RecId.", nameof(entry));

        string directory = Path.Combine(DirectoryPath, entry.RecId);
        return await JournalFileStore.WritePendingFromJsonAsync(
            directory, entry, entry.ResultJson, entry.RawRunDataJson, ct).ConfigureAwait(false);
    }

    /// <summary>枚举目录下所有可读的兜底条目目录（跳过损坏/残留目录，不阻塞恢复）。</summary>
    public IReadOnlyList<(string EntryDirectory, TestRunJournalEntry Entry)> ReadRawEntries()
    {
        if (!Directory.Exists(DirectoryPath))
            return Array.Empty<(string, TestRunJournalEntry)>();

        var result = new List<(string, TestRunJournalEntry)>();
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(DirectoryPath))
            {
                TestRunJournalEntry? entry = JournalFileStore.TryReadManifest(directory);
                if (entry != null && !string.IsNullOrWhiteSpace(entry.RecId))
                    result.Add((directory, entry));
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return result;
    }

    /// <summary>删除一份兜底条目目录（job.JournalPath 指向其中的 raw.json）。</summary>
    public static void TryDeleteEntryFile(string rawPath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(rawPath);
            if (!string.IsNullOrEmpty(directory) && File.Exists(JournalFileStore.RawPath(directory)))
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
        }
        catch
        {
            // 落到单文件清理兜底。
        }
        TryDelete(rawPath);
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 文件被占用时留待下次清理，不影响主流程。
        }
    }
}
