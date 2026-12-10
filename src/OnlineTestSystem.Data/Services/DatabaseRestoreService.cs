using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public sealed record RestoreVerificationResult(
    bool Success,
    string RestoredPath,
    string? Error,
    int TestRecordCount,
    int ModelCount,
    int CalibrationCount,
    int AuditCount,
    int UserCount,
    /// <summary>Error 的本地化资源键；界面用 <c>Loc.T(ErrorKey, Error)</c> 取文案。</summary>
    string? ErrorKey = null);

public sealed record RestoreExecutionResult(
    bool Success,
    string PreRestorePath,
    string? Error,
    string? Warning = null,
    string? ErrorKey = null,
    string? WarningKey = null);

/// <summary>
/// 备份恢复演练：把备份复制到独立目录，再按应用启动路径打开（含迁移与种子），
/// 核对测试记录、机型配方与审计记录。全程只操作副本，不覆盖生产库。
/// </summary>
public sealed class DatabaseRestoreService
{
    private readonly AuditAnchorStore? _auditAnchorStore;

    public DatabaseRestoreService(AuditAnchorStore? auditAnchorStore = null)
    {
        _auditAnchorStore = auditAnchorStore;
    }

    /// <summary>恢复演练副本保留数量；超过后按最后写入时间清理最旧的。</summary>
    private const int KeepRestoreCopies = 3;

    public async Task<RestoreVerificationResult> VerifyAsync(
        string backupPath,
        string restoreRoot,
        CancellationToken ct = default)
    {
        string restoredPath = string.Empty;
        string stage = "copy backup";

        try
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                return Failed(string.Empty, "RstErrBackupMissing", "Backup file does not exist.");
            if (new FileInfo(backupPath).Length == 0)
                return Failed(string.Empty, "RstErrBackupEmpty", "Backup file is empty.");

            Directory.CreateDirectory(restoreRoot);
            string directory = Path.Combine(restoreRoot, $"Restore_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
            Directory.CreateDirectory(directory);
            restoredPath = Path.Combine(directory, "OnlineTest.db");
            File.Copy(backupPath, restoredPath, overwrite: false);

            stage = "open restored copy";
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={restoredPath}")
                .Options;
            await using var db = new AppDbContext(options);

            stage = "integrity check";
            await db.Database.OpenConnectionAsync(ct);
            string? integrity;
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "PRAGMA integrity_check;";
                integrity = Convert.ToString(await command.ExecuteScalarAsync(ct));
            }
            await db.Database.CloseConnectionAsync();
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                return Failed(restoredPath, "RstErrIntegrity",
                    "SQLite integrity check returned '{0}'.", integrity ?? "(null)");

            // 与应用启动一致的路径：缺迁移就补迁移、缺种子就补种子；
            // 如果备份来自旧版本，这一步还能验证升级不会在恢复副本上崩掉。
            stage = "initialize restored copy";
            await DatabaseInitializer.InitializeAsync(db, ct);

            stage = "verify business tables";
            string sidecarPath = DatabaseBackupService.GetAuditAnchorSidecarPath(backupPath);
            var sidecar = await AuditAnchorStore.ReadPathDetailedAsync(sidecarPath, ct);
            // 「没有侧车」是允许的（旧备份，或被备份服务警告过）；「侧车读不出来」必须判失败，
            // 否则一份锚定被人换坏的备份会顺利通过校验。
            if (sidecar.IsUnreadable)
                return Failed(restoredPath, "RstErrAnchorUnreadable",
                    "Audit anchor sidecar is unreadable: {0}", sidecar.Problem ?? "unknown");

            if (sidecar.Anchor is { } anchor)
            {
                if (anchor.LastId > 0 && !string.IsNullOrEmpty(anchor.LastHash))
                {
                    var anchoredHead = await db.AuditEntries.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Id == anchor.LastId, ct);
                    if (anchoredHead == null
                        || !string.Equals(anchoredHead.Hash, anchor.LastHash, StringComparison.OrdinalIgnoreCase))
                    {
                        return Failed(restoredPath, "RstErrAnchorMismatch", "Audit anchor sidecar does not match the backup database.");
                    }
                }
            }

            int testRecords = await db.TestRecords.CountAsync(ct);
            int models = await db.VacuumSettings.CountAsync(ct);
            int calibrations = await db.CalibrationProfiles.CountAsync(ct);
            int audits = await db.AuditEntries.CountAsync(ct);
            int users = await db.Users.CountAsync(ct);

            return new RestoreVerificationResult(
                true, restoredPath, null, testRecords, models, calibrations, audits, users);
        }
        catch (Exception ex)
        {
            return Failed(restoredPath, "RstErrStage", "{0}: {1}", stage, ex.Message);
        }
        finally
        {
            PruneRestoreCopies(restoreRoot, KeepRestoreCopies);
        }
    }

    /// <summary>
    /// 从备份恢复生产库。恢复前先用 SQLite BackupDatabase 生成当前库的一致性副本，
    /// 恢复成功后必须重启应用；恢复前会先对备份做完整性和业务表验证。
    /// </summary>
    public async Task<RestoreExecutionResult> RestoreToProductionAsync(
        string backupPath,
        string productionPath,
        string restoreRoot,
        string preRestoreDirectory,
        CancellationToken ct = default)
    {
        bool databaseReplaced = false;
        string preRestorePath = string.Empty;
        string temporary = productionPath + ".restore_tmp";
        try
        {
            var verification = await VerifyAsync(backupPath, restoreRoot, ct);
            if (!verification.Success)
                return new RestoreExecutionResult(
                    false, string.Empty, verification.Error, ErrorKey: verification.ErrorKey);

            if (string.IsNullOrWhiteSpace(productionPath) || !File.Exists(productionPath))
                return new RestoreExecutionResult(
                    false, string.Empty, "Production database does not exist.",
                    ErrorKey: "RstErrProductionMissing");

            // 维护锁而不是审计锁：恢复要删 -wal/-shm 再整体替换文件，
            // 统计/告警/仓储写入在旧实现里都不拿审计锁，替换窗口里照样能开连接把 sidecar 建回来。
            // 这里必须独占所有业务写入，并等它们全部写完再动文件。
            using var auditWrite = await DatabaseWriteGate.EnterMaintenanceAsync(ct);
            Directory.CreateDirectory(preRestoreDirectory);
            preRestorePath = Path.Combine(
                preRestoreDirectory, $"PreRestore_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");

            using (var source = new SqliteConnection($"Data Source={productionPath}"))
            using (var destination = new SqliteConnection($"Data Source={preRestorePath}"))
            {
                source.Open();
                destination.Open();
                source.BackupDatabase(destination);
            }

            if (_auditAnchorStore != null)
                await _auditAnchorStore.CopyToPathAsync(
                    DatabaseBackupService.GetAuditAnchorSidecarPath(preRestorePath), ct);

            SqliteConnection.ClearAllPools();
            DeleteRequired(productionPath + "-wal");
            DeleteRequired(productionPath + "-shm");

            File.Copy(backupPath, temporary, overwrite: true);
            if (File.Exists(productionPath))
                File.Replace(temporary, productionPath, null, ignoreMetadataErrors: true);
            else
                File.Move(temporary, productionPath);
            databaseReplaced = true;

            if (_auditAnchorStore != null)
            {
                string sourceAnchor = DatabaseBackupService.GetAuditAnchorSidecarPath(backupPath);
                if (File.Exists(sourceAnchor))
                    await _auditAnchorStore.CopyFromPathAsync(sourceAnchor, ct);
                else
                    await _auditAnchorStore.DeleteAsync(ct);
            }

            return new RestoreExecutionResult(true, preRestorePath, null);
        }
        catch (Exception ex)
        {
            if (databaseReplaced)
            {
                return new RestoreExecutionResult(
                    true,
                    preRestorePath,
                    null,
                    "The database was replaced, but the external audit anchor could not be updated. " + ex.Message,
                    WarningKey: "RstWarnAnchorUpdate");
            }
            return new RestoreExecutionResult(false, string.Empty, ex.Message);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // WAL/SHM 文件被占用时保留，由下次启动的 SQLite 自行处理。
        }
    }

    private static void DeleteRequired(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Cannot release SQLite sidecar '{path}'. Close every database user before restore.", ex);
        }
    }

    /// <summary>只保留最近 keep 份 Restore_* 副本，返回删除数量。</summary>
    public static int PruneRestoreCopies(string restoreRoot, int keep = KeepRestoreCopies)
    {
        if (string.IsNullOrWhiteSpace(restoreRoot) || !Directory.Exists(restoreRoot))
            return 0;

        var directories = new DirectoryInfo(restoreRoot)
            .EnumerateDirectories("Restore_*", SearchOption.TopDirectoryOnly)
            .OrderByDescending(x => x.LastWriteTimeUtc)
            .Skip(Math.Max(1, keep))
            .ToList();

        int deleted = 0;
        foreach (var directory in directories)
        {
            try
            {
                directory.Delete(recursive: true);
                deleted++;
            }
            catch
            {
                // 副本被占用或权限不足时保留，下次再清。
            }
        }

        return deleted;
    }

    private static RestoreVerificationResult Failed(
        string restoredPath,
        string errorKey,
        string errorFormat,
        params object[] args)
        => new(false, restoredPath, args.Length == 0 ? errorFormat : string.Format(errorFormat, args),
            0, 0, 0, 0, 0, errorKey);
}
