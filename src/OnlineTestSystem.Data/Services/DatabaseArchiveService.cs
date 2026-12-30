using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>归档预览：告诉操作员「这次会移动多少条」，确认前不执行任何删除。</summary>
public sealed record ArchivePreview(
    DateTime MonthStart,
    DateTime MonthEndExclusive,
    int RecordCount,
    long EstimatedBytes,
    bool MonthIsComplete);

/// <summary>归档执行结果。</summary>
public sealed record ArchiveExecutionResult(
    bool Success,
    string? ArchivePath,
    string? SafetyBackupPath,
    int ArchivedRecords,
    int DeletedRecords,
    long ArchiveBytes,
    string? Error);

/// <summary>从归档库按时间范围恢复的预览/结果。</summary>
public sealed record ArchiveRestorePreview(string ArchivePath, int RecordCount, long EstimatedBytes);

public sealed record ArchiveRestoreResult(
    bool Success,
    int Inserted,
    int Skipped,
    string? Error);

/// <summary>归档清单条目，随归档文件放在同一目录的 JSON 清单中。</summary>
public sealed record ArchiveManifestEntry(
    string Month,
    string FilePath,
    int RecordCount,
    long SizeBytes,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public string SizeText => SizeBytes switch
    {
        >= 1024L * 1024 * 1024 => $"{SizeBytes / 1024.0 / 1024 / 1024:0.00} GB",
        >= 1024L * 1024 => $"{SizeBytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{SizeBytes / 1024.0:0.0} KB",
        _ => $"{SizeBytes} B"
    };

    public string RecordCountText => RecordCount.ToString("N0");
}

/// <summary>
/// 按月归档与按时间范围恢复。
///
/// 安全约定：
/// · 只允许归档「已经完整结束的月份」，当月数据不允许移动；
/// · 移动前强制生成一份整库 VACUUM 备份，备份失败则不归档；
/// · 归档库先写入并核对条数，核对成功后才允许从主库删除；
/// · 恢复只做 INSERT OR IGNORE（靠 RecId 幂等），不会删除主库现有记录。
/// </summary>
public sealed class DatabaseArchiveService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly DatabaseBackupService _backup;
    private readonly string _archiveRoot;
    private readonly string _manifestPath;

    public DatabaseArchiveService(
        IDbContextFactory<AppDbContext> factory,
        DatabaseBackupService backup,
        string? archiveRoot = null)
    {
        _factory = factory;
        _backup = backup;
        _archiveRoot = string.IsNullOrWhiteSpace(archiveRoot)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "Archives")
            : archiveRoot;
        _manifestPath = Path.Combine(_archiveRoot, "archive-manifest.json");
    }

    public string ArchiveRoot => _archiveRoot;

    public IReadOnlyList<ArchiveManifestEntry> ListArchives()
    {
        if (!File.Exists(_manifestPath)) return Array.Empty<ArchiveManifestEntry>();
        try
        {
            var entries = JsonSerializer.Deserialize<List<ArchiveManifestEntry>>(
                File.ReadAllText(_manifestPath), JsonOptions);
            return entries?
                .Where(x => File.Exists(x.FilePath))
                .OrderByDescending(x => x.Month, StringComparer.Ordinal)
                .ToList() ?? new List<ArchiveManifestEntry>();
        }
        catch
        {
            return Array.Empty<ArchiveManifestEntry>();
        }
    }

    public async Task<ArchivePreview> PreviewMonthAsync(DateTime monthStart, CancellationToken ct = default)
    {
        var (start, end) = NormalizeMonth(monthStart);
        bool complete = end <= DateTime.Today;
        if (!complete)
            return new ArchivePreview(start, end, 0, 0, false);

        await using var db = await _factory.CreateDbContextAsync(ct);
        int count = await db.TestRecords.AsNoTracking()
            .CountAsync(x => x.AddTime >= start && x.AddTime < end, ct);

        return new ArchivePreview(start, end, count, EstimateBytes(count), true);
    }

    public async Task<ArchiveExecutionResult> ArchiveMonthAsync(
        DateTime monthStart,
        string backupDirectory,
        bool deleteAfterArchive,
        CancellationToken ct = default)
    {
        var (start, end) = NormalizeMonth(monthStart);
        if (end > DateTime.Today)
            return Failed("Only completed months can be archived.");

        try
        {
            // 先做整库安全备份：归档会从主库删除记录，这一步不能省。
            string safetyBackup = await _backup.BackupAsync(backupDirectory, ct);
            Directory.CreateDirectory(_archiveRoot);

            string archivePath = Path.Combine(_archiveRoot, $"OnlineTest_Archive_{start:yyyyMM}.db");
            await EnsureArchiveDatabaseAsync(archivePath, ct);

            await using var production = await _factory.CreateDbContextAsync(ct);
            string productionPath = production.Database.GetDbConnection().DataSource ?? string.Empty;
            if (string.IsNullOrWhiteSpace(productionPath) || !File.Exists(productionPath))
                return Failed("Production database path could not be resolved.");

            using var maintenance = await DatabaseWriteGate.EnterMaintenanceAsync(ct);

            int inserted;
            int archivedTotal;
            int deleted = 0;
            await using (var connection = new SqliteConnection($"Data Source={archivePath}"))
            {
                await connection.OpenAsync(ct);

                // 关键：从「安全备份」而不是活的 production 拷数据。
                // 备份完成后到归档执行之间仍可能有新测试落库；从活库拷贝再删除，
                // 会把「备份里没有、但已被删」的记录变成不可恢复的数据丢失。
                await AttachAsync(connection, safetyBackup, "snapshot", ct);

                await using (var verifyColumns = connection.CreateCommand())
                {
                    verifyColumns.CommandText = "PRAGMA main.table_info(testrecord);";
                    if (!await HasRowsAsync(verifyColumns, ct))
                        return Failed("Archive database has no testrecord table.");
                }

                await using (var insert = connection.CreateCommand())
                {
                    insert.CommandText =
                        "INSERT OR IGNORE INTO main.testrecord " +
                        "SELECT * FROM snapshot.testrecord WHERE AddTime >= $from AND AddTime < $to;";
                    insert.Parameters.AddWithValue("$from", start);
                    insert.Parameters.AddWithValue("$to", end);
                    inserted = await insert.ExecuteNonQueryAsync(ct);
                }

                await using (var count = connection.CreateCommand())
                {
                    count.CommandText =
                        "SELECT COUNT(*) FROM main.testrecord WHERE AddTime >= $from AND AddTime < $to;";
                    count.Parameters.AddWithValue("$from", start);
                    count.Parameters.AddWithValue("$to", end);
                    archivedTotal = Convert.ToInt32(await count.ExecuteScalarAsync(ct) ?? 0);
                }

                // 归档库核对通过后才允许删主库，避免「归档写了一半但主库已删」。
                if (archivedTotal <= 0 && inserted <= 0)
                    return Failed("Archive verification returned zero records; production data was not deleted.");

                if (deleteAfterArchive)
                {
                    await AttachAsync(connection, productionPath, "source", ct);
                    await using (var delete = connection.CreateCommand())
                    {
                        // 只删除「本次已归档」的 RecId：备份之后新写入的记录不在归档库中，
                        // 因此不会被误删（这正是「归档窗口内仍有生产」时的安全边界）。
                        delete.CommandText =
                            "DELETE FROM source.testrecord " +
                            "WHERE AddTime >= $from AND AddTime < $to " +
                            "AND RecId IN (SELECT RecId FROM main.testrecord WHERE AddTime >= $from AND AddTime < $to);";
                        delete.Parameters.AddWithValue("$from", start);
                        delete.Parameters.AddWithValue("$to", end);
                        deleted = await delete.ExecuteNonQueryAsync(ct);
                    }
                    await DetachAsync(connection, "source", ct);
                }

                await DetachAsync(connection, "snapshot", ct);
            }

            var file = new FileInfo(archivePath);
            UpdateManifest(new ArchiveManifestEntry(
                Month: start.ToString("yyyy-MM"),
                FilePath: archivePath,
                RecordCount: archivedTotal,
                SizeBytes: file.Exists ? file.Length : 0,
                CreatedAt: DateTime.Now,
                UpdatedAt: DateTime.Now));

            return new ArchiveExecutionResult(
                true, archivePath, safetyBackup, archivedTotal, deleted,
                file.Exists ? file.Length : 0, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(ex.Message);
        }
    }

    public async Task<ArchiveRestorePreview> PreviewRestoreAsync(
        string archivePath,
        DateTime from,
        DateTime toExclusive,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return new ArchiveRestorePreview(archivePath, 0, 0);

        await using var connection = new SqliteConnection($"Data Source={archivePath}");
        await connection.OpenAsync(ct);
        await using var count = connection.CreateCommand();
        count.CommandText =
            "SELECT COUNT(*) FROM testrecord WHERE AddTime >= $from AND AddTime < $to;";
        count.Parameters.AddWithValue("$from", from);
        count.Parameters.AddWithValue("$to", toExclusive);
        int records = Convert.ToInt32(await count.ExecuteScalarAsync(ct) ?? 0);
        return new ArchiveRestorePreview(archivePath, records, EstimateBytes(records));
    }

    /// <summary>把归档库指定时间范围的记录插回主库；INSERT OR IGNORE 保证重复执行不多写。</summary>
    public async Task<ArchiveRestoreResult> RestoreRangeAsync(
        string archivePath,
        DateTime from,
        DateTime toExclusive,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return new ArchiveRestoreResult(false, 0, 0, "Archive file does not exist.");
        if (toExclusive <= from)
            return new ArchiveRestoreResult(false, 0, 0, "Time range is empty.");

        try
        {
            await using var production = await _factory.CreateDbContextAsync(ct);
            string productionPath = production.Database.GetDbConnection().DataSource ?? string.Empty;
            if (string.IsNullOrWhiteSpace(productionPath) || !File.Exists(productionPath))
                return new ArchiveRestoreResult(false, 0, 0, "Production database path could not be resolved.");

            using var maintenance = await DatabaseWriteGate.EnterMaintenanceAsync(ct);

            await using var connection = new SqliteConnection($"Data Source={productionPath}");
            await connection.OpenAsync(ct);
            await AttachAsync(connection, archivePath, "archive", ct);

            int before = await CountAsync(connection, "main", from, toExclusive, ct);
            int inserted;
            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText =
                    "INSERT OR IGNORE INTO main.testrecord " +
                    "SELECT * FROM archive.testrecord WHERE AddTime >= $from AND AddTime < $to;";
                insert.Parameters.AddWithValue("$from", from);
                insert.Parameters.AddWithValue("$to", toExclusive);
                inserted = await insert.ExecuteNonQueryAsync(ct);
            }

            await DetachAsync(connection, "archive", ct);
            return new ArchiveRestoreResult(true, inserted, Math.Max(0, before), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ArchiveRestoreResult(false, 0, 0, ex.Message);
        }
    }

    /// <summary>删除归档文件及清单条目（供「清理前预览」确认后调用）。</summary>
    public int DeleteArchive(string archivePath)
    {
        try
        {
            if (File.Exists(archivePath)) File.Delete(archivePath);
            var entries = ListArchives().Where(x => !string.Equals(
                x.FilePath, archivePath, StringComparison.OrdinalIgnoreCase)).ToList();
            WriteManifest(entries);
            return 1;
        }
        catch
        {
            return 0;
        }
    }

    private async Task EnsureArchiveDatabaseAsync(string archivePath, CancellationToken ct)
    {
        if (File.Exists(archivePath)) return;
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={archivePath}")
            .Options;
        await using var archive = new AppDbContext(options);
        await archive.Database.EnsureCreatedAsync(ct);
    }

    private static async Task AttachAsync(SqliteConnection connection, string path, string alias, CancellationToken ct)
    {
        await using var attach = connection.CreateCommand();
        attach.CommandText = $"ATTACH DATABASE $path AS {alias};";
        attach.Parameters.AddWithValue("$path", path);
        await attach.ExecuteNonQueryAsync(ct);
    }

    private static async Task DetachAsync(SqliteConnection connection, string alias, CancellationToken ct)
    {
        await using var detach = connection.CreateCommand();
        detach.CommandText = $"DETACH DATABASE {alias};";
        await detach.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> HasRowsAsync(SqliteCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct);
    }

    private static async Task<int> CountAsync(
        SqliteConnection connection, string schema, DateTime from, DateTime toExclusive, CancellationToken ct)
    {
        await using var count = connection.CreateCommand();
        count.CommandText = $"SELECT COUNT(*) FROM {schema}.testrecord WHERE AddTime >= $from AND AddTime < $to;";
        count.Parameters.AddWithValue("$from", from);
        count.Parameters.AddWithValue("$to", toExclusive);
        return Convert.ToInt32(await count.ExecuteScalarAsync(ct) ?? 0);
    }

    private static (DateTime Start, DateTime End) NormalizeMonth(DateTime monthStart)
    {
        DateTime start = new(monthStart.Year, monthStart.Month, 1);
        return (start, start.AddMonths(1));
    }

    /// <summary>估算归档体积：以每条 500B 作为保守上限，仅用于清理/归档前预览。</summary>
    private static long EstimateBytes(int records) => Math.Max(0, records) * 500L;

    private void UpdateManifest(ArchiveManifestEntry entry)
    {
        Directory.CreateDirectory(_archiveRoot);
        var entries = ListArchives().ToList();
        int index = entries.FindIndex(x => string.Equals(x.Month, entry.Month, StringComparison.Ordinal));
        if (index >= 0)
        {
            var previous = entries[index];
            entries[index] = entry with
            {
                CreatedAt = previous.CreatedAt,
                RecordCount = entry.RecordCount,
                SizeBytes = entry.SizeBytes,
                UpdatedAt = DateTime.Now
            };
        }
        else
        {
            entries.Add(entry);
        }

        WriteManifest(entries.OrderByDescending(x => x.Month, StringComparer.Ordinal).ToList());
    }

    private void WriteManifest(IReadOnlyList<ArchiveManifestEntry> entries)
    {
        Directory.CreateDirectory(_archiveRoot);
        string temp = _manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, _manifestPath, overwrite: true);
    }

    private static ArchiveExecutionResult Failed(string error)
        => new(false, null, null, 0, 0, 0, error);
}