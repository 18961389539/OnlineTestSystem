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
    int UserCount);

/// <summary>
/// 备份恢复演练：把备份复制到独立目录，再按应用启动路径打开（含迁移与种子），
/// 核对测试记录、机型配方与审计记录。全程只操作副本，不覆盖生产库。
/// </summary>
public sealed class DatabaseRestoreService
{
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
                return Failed(string.Empty, "Backup file does not exist.");
            if (new FileInfo(backupPath).Length == 0)
                return Failed(string.Empty, "Backup file is empty.");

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
                return Failed(restoredPath, $"SQLite integrity check returned '{integrity}'.");

            // 与应用启动一致的路径：缺迁移就补迁移、缺种子就补种子；
            // 如果备份来自旧版本，这一步还能验证升级不会在恢复副本上崩掉。
            stage = "initialize restored copy";
            await DatabaseInitializer.InitializeAsync(db, ct);

            stage = "verify business tables";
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
            return Failed(restoredPath, $"{stage}: {ex.Message}");
        }
    }

    private static RestoreVerificationResult Failed(string restoredPath, string error)
        => new(false, restoredPath, error, 0, 0, 0, 0, 0);
}
