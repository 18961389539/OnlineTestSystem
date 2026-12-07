using System.Text;
using System.Text.Json;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

public sealed record PendingReplayResult(int Saved, int Remaining, Exception? Error);

/// <summary>
/// 测试结果补存队列。数据库暂时不可写时，记录先落到本地文件而不是同一个库，
/// 这样「库写不进去」不会连带把待补存数据也弄丢；重启后按 RecId 重放。
///
/// 一条记录一个文件，文件名为 RecId，写入采用临时文件 + 原子改名，
/// 避免断电时留下半截 JSON。重放成功的文件立即删除，失败则保留。
/// </summary>
public sealed class PendingTestRecordStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public PendingTestRecordStore(string? directory = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "PendingRecords")
            : directory;
    }

    public string DirectoryPath { get; }

    public int Count()
    {
        if (!Directory.Exists(DirectoryPath)) return 0;
        return Directory.EnumerateFiles(DirectoryPath, "*.json", SearchOption.TopDirectoryOnly).Count();
    }

    public async Task<bool> EnqueueAsync(TestRecord record, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(record.RecId))
            throw new ArgumentException("TestRecord.RecId is required for the pending queue.", nameof(record));

        Directory.CreateDirectory(DirectoryPath);
        string target = Path.Combine(DirectoryPath, record.RecId + ".json");
        if (File.Exists(target)) return false;

        string temp = Path.Combine(DirectoryPath, $".{record.RecId}.{Guid.NewGuid():N}.tmp");
        string json = JsonSerializer.Serialize(record, JsonOptions);
        await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct);
        File.Move(temp, target);

        return true;
    }

    /// <summary>
    /// 按时间顺序重放。遇到第一条仍写不进去的记录就停止，保留剩余文件等待下次重试；
    /// 这样数据库持续不可写时不会对每条记录都反复开库。
    /// </summary>
    public async Task<PendingReplayResult> ReplayAsync(
        Func<TestRecord, Task> persist,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(DirectoryPath))
            return new PendingReplayResult(0, 0, null);

        int saved = 0;
        foreach (string file in EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();

            TestRecord? record;
            try
            {
                string json = await File.ReadAllTextAsync(file, ct);
                record = JsonSerializer.Deserialize<TestRecord>(json, JsonOptions);
            }
            catch (JsonException)
            {
                Quarantine(file);
                continue;
            }

            if (record == null || string.IsNullOrWhiteSpace(record.RecId))
            {
                Quarantine(file);
                continue;
            }

            try
            {
                await persist(record);
                File.Delete(file);
                saved++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new PendingReplayResult(saved, Count(), ex);
            }
        }

        return new PendingReplayResult(saved, Count(), null);
    }

    private IEnumerable<string> EnumerateFiles()
        => Directory.EnumerateFiles(DirectoryPath, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal);

    /// <summary>损坏文件改名保留，便于事后排查，不阻塞后续记录。</summary>
    private static void Quarantine(string file)
    {
        try
        {
            File.Move(file, file + ".corrupt", overwrite: true);
        }
        catch
        {
            // 文件被占用时下次再处理
        }
    }
}
