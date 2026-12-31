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
    private readonly AuditAnchorStore? _auditAnchorStore;

    public DatabaseBackupService(IDbContextFactory<AppDbContext> factory, AuditAnchorStore? auditAnchorStore = null)
    {
        _factory = factory;
        _auditAnchorStore = auditAnchorStore;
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

    /// <summary>
    /// 解析备份目录：配置为空时使用数据根目录下的 Backups；
    /// 相对路径同样相对数据根目录解析，避免备份再跟着程序目录分叉。
    /// </summary>
    public static string ResolveDirectory(string? configured, string dataRoot)
    {
        string root = string.IsNullOrWhiteSpace(dataRoot) ? AppContext.BaseDirectory : dataRoot.Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string trimmed = configured.Trim();
            return Path.IsPathRooted(trimmed)
                ? trimmed
                : Path.GetFullPath(Path.Combine(root, trimmed));
        }

        return Path.GetFullPath(Path.Combine(root, "Backups"));
    }

    /// <summary>
    /// 最近一次备份的降级说明。非 null 表示备份文件本身可用、但审计锚定侧车没写成功，
    /// 该备份的完整性校验只能依赖库内链尾（<see cref="GetAuditAnchorSidecarPath"/> 不存在）。
    /// <para>
    /// 三个属性面向不同读者：<see cref="LastBackupWarning"/> 是英文技术描述（日志、排障、
    /// 单测断言都靠它）；<see cref="LastBackupWarningKey"/> 是界面本地化资源键；
    /// <see cref="LastBackupWarningDetail"/> 是该键的占位参数。
    /// </para>
    /// </summary>
    public string? LastBackupWarning { get; private set; }

    /// <summary>本地化资源键；为 null 表示没有告警。</summary>
    public string? LastBackupWarningKey { get; private set; }

    /// <summary>本地化文案的占位参数（失败原因 / 锚定文件路径）。</summary>
    public string? LastBackupWarningDetail { get; private set; }

    public async Task<string> BackupAsync(string backupDirectory, CancellationToken ct = default)
    {
        // 与恢复互斥，同时把并发备份（手动点一次 + 定时到点）串行化：
        // 否则同一个实例的 LastBackupWarning* 会被两次调用互相覆盖，
        // 现场看到的告警可能属于上一次备份。
        using var operationLock = await DatabaseWriteGate.EnterBackupAsync(ct);

        LastBackupWarning = null;
        LastBackupWarningKey = null;
        LastBackupWarningDetail = null;
        Directory.CreateDirectory(backupDirectory);

        string target = Path.Combine(
            backupDirectory,
            $"OnlineTest_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");

        // 锚定必须在 VACUUM 之前取：备份是那一刻的一致快照，之后审计还会继续推进，
        // 用「之后」的锚定会让这份备份永远校验不过（锚定的链头在备份里根本不存在）。
        // 读锚定只是读一个外部 JSON 文件，不需要审计门闩；而 VACUUM 期间持门闩
        // 会把整个界面的审计写入（保存配方、登录、打印……）一起卡住。
        AuditAnchor? anchorSnapshot = null;
        if (_auditAnchorStore != null)
        {
            var read = await _auditAnchorStore.ReadDetailedAsync(ct);
            anchorSnapshot = read.Anchor;
            if (read.IsUnreadable)
            {
                LastBackupWarning =
                    $"Audit anchor '{_auditAnchorStore.Path}' is unreadable ({read.Problem}); the backup has no anchor sidecar.";
                LastBackupWarningKey = "BkpWarnAnchorUnreadable";
                LastBackupWarningDetail = read.Problem;
            }
        }

        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.OpenConnectionAsync(ct);

        // VACUUM INTO 的目标路径不能用参数占位符，只能转义单引号。
        // 路径由程序生成（备份目录 + 时间戳），不含用户输入。
        string escaped = target.Replace("'", "''");
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{escaped}';", ct);
#pragma warning restore EF1002

        if (_auditAnchorStore != null && anchorSnapshot != null)
        {
            try
            {
                using var sidecar = new AuditAnchorStore(GetAuditAnchorSidecarPath(target));
                await sidecar.WriteAsync(anchorSnapshot, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 侧车写失败不该把一份已经生成好的备份判死：库文件是完整的，
                // 恢复时侧车缺失只会让校验退化为「只看库内链尾」。
                LastBackupWarning = $"Audit anchor sidecar could not be written: {ex.Message}";
                LastBackupWarningKey = "BkpWarnAnchorSidecarFailed";
                LastBackupWarningDetail = ex.Message;
            }
        }

        return target;
    }

    /// <summary>
    /// 最近一次自动清理没能删掉的旧备份份数（被占用/无权限）。0 表示全部清理成功。
    /// 界面不看这个值也安全，但维护服务应该记一条告警，否则「保留份数」失效时无人知道。
    /// </summary>
    public int LastPruneFailedCount { get; private set; }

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
        LastPruneFailedCount = PruneDetailed(backupDirectory, retention).Failed;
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

    public static string GetAuditAnchorSidecarPath(string databasePath)
        => databasePath + ".audit-anchor.json";

    /// <summary>只保留最近 keep 份，返回删除数量。</summary>
    public static int Prune(string backupDirectory, int keep)
        => PruneDetailed(backupDirectory, keep).Deleted;

    /// <summary>
    /// 只保留最近 keep 份，并如实回报删不掉的数量。
    /// 备份目录可能被资源管理器/杀软/另一端进程占着，删不掉是常态；
    /// 以前静默跳过会让「保留份数」形同虚设，磁盘慢慢被旧备份填满。
    /// </summary>
    public static BackupPruneResult PruneDetailed(string backupDirectory, int keep)
    {
        keep = Math.Max(1, keep);
        var files = ListBackups(backupDirectory).Skip(keep).ToList();

        int deleted = 0, failed = 0;
        foreach (var file in files)
        {
            try
            {
                file.Delete();
                string anchorPath = GetAuditAnchorSidecarPath(file.FullName);
                if (File.Exists(anchorPath)) File.Delete(anchorPath);
                deleted++;
            }
            catch
            {
                // 被占用/无权限时保留，下次再清
                failed++;
            }
        }
        return new BackupPruneResult(deleted, failed);
    }
}

/// <summary>清理旧备份的结果：删掉几份、几份没删掉（被占用/无权限）。</summary>
public sealed record BackupPruneResult(int Deleted, int Failed)
{
    public bool HasFailures => Failed > 0;
}
