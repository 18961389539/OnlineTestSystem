using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public sealed record DatabaseFileInfo(string Path, long SizeBytes, DateTime? LastWriteTime)
{
    public string SizeText => SizeBytes switch
    {
        >= 1024L * 1024 * 1024 => $"{SizeBytes / 1024.0 / 1024 / 1024:0.00} GB",
        >= 1024L * 1024 => $"{SizeBytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{SizeBytes / 1024.0:0.0} KB",
        _ => $"{SizeBytes} B"
    };
}

/// <summary>
/// SQLite 备份。用 VACUUM INTO 而不是直接拷文件：WAL 模式下直接复制 .db 可能拿到
/// 不含最新提交的半成品；VACUUM INTO 会生成一致快照，且自动整理碎片。
/// </summary>
public sealed class DatabaseBackupService
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public DatabaseBackupService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<DatabaseFileInfo> GetInfoAsync(CancellationToken ct = default)
    {
        string path = await GetDatabasePathAsync(ct);
        var file = new FileInfo(path);
        if (!file.Exists) return new DatabaseFileInfo(path, 0, null);

        // WAL 模式下真实占用 = 主库 + -wal + -shm，不能只看 .db 文件。
        long size = file.Length;
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            var sidecar = new FileInfo(path + suffix);
            if (sidecar.Exists) size += sidecar.Length;
        }

        return new DatabaseFileInfo(file.FullName, size, file.LastWriteTime);
    }

    public async Task<string> GetDatabasePathAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return db.Database.GetDbConnection().DataSource ?? string.Empty;
    }

    /// <summary>解析备份目录：配置为空时使用导出目录下的 Backup；相对路径按程序目录解析。</summary>
    public static string ResolveDirectory(string? configured, string exportDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string trimmed = configured.Trim();
            return Path.IsPathRooted(trimmed)
                ? trimmed
                : Path.Combine(AppContext.BaseDirectory, trimmed);
        }

        return Path.Combine(exportDirectory, "Backup");
    }

    public async Task<string> BackupAsync(string backupDirectory, CancellationToken ct = default)
    {
        Directory.CreateDirectory(backupDirectory);

        string target = Path.Combine(
            backupDirectory,
            $"OnlineTest_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");

        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.OpenConnectionAsync(ct);

        // VACUUM INTO 的目标路径不能用参数占位符，只能转义单引号。
        // 路径由程序生成（备份目录 + 时间戳），不含用户输入。
        string escaped = target.Replace("'", "''");
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{escaped}';", ct);
#pragma warning restore EF1002

        return target;
    }

    /// <summary>启动时按间隔自动备份；未到期返回 null。</summary>
    public async Task<string?> AutoBackupIfDueAsync(
        string backupDirectory,
        int retention,
        TimeSpan interval,
        CancellationToken ct = default)
    {
        var latest = ListBackups(backupDirectory).FirstOrDefault();
        if (latest != null && DateTime.Now - latest.LastWriteTime < interval)
            return null;

        string path = await BackupAsync(backupDirectory, ct);
        Prune(backupDirectory, retention);
        return path;
    }

    public static IReadOnlyList<FileInfo> ListBackups(string backupDirectory)
    {
        if (!Directory.Exists(backupDirectory)) return Array.Empty<FileInfo>();

        return new DirectoryInfo(backupDirectory)
            .EnumerateFiles("OnlineTest_*.db", SearchOption.TopDirectoryOnly)
            .OrderByDescending(x => x.LastWriteTime)
            .ToList();
    }

    /// <summary>只保留最近 keep 份，返回删除数量。</summary>
    public static int Prune(string backupDirectory, int keep)
    {
        keep = Math.Max(1, keep);
        var files = ListBackups(backupDirectory).Skip(keep).ToList();

        int deleted = 0;
        foreach (var file in files)
        {
            try
            {
                file.Delete();
                deleted++;
            }
            catch
            {
                // 被占用/无权限时保留，下次再清
            }
        }
        return deleted;
    }
}
