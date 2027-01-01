using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class DeviceOpsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _logDir;
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;
    private readonly DatabaseBackupService _backup;
    private readonly ConfigPackageService _config;
    private readonly DiagnosticsExporter _diagnostics;

    public DeviceOpsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_ops_{Guid.NewGuid():N}");
        _logDir = Path.Combine(_tempDir, "logs");
        Directory.CreateDirectory(_logDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "ops.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _repo = new OnlineTestRepository(_factory);
        _backup = new DatabaseBackupService(_factory);
        _config = new ConfigPackageService(_factory);
        _diagnostics = new DiagnosticsExporter(_repo, _config, _backup);
    }

    [Fact]
    public async Task Backup_CreatesOpenableSnapshot()
    {
        string dir = Path.Combine(_tempDir, "backup");
        string path = await _backup.BackupAsync(dir);

        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);

        // 备份必须是一份可打开的完整库，而不是半个 WAL
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM password;";
        Assert.True(Convert.ToInt64(await command.ExecuteScalarAsync()) > 0);
    }

    [Fact]
    public async Task RestoreVerification_CopiesBackupAndKeepsProductionIntact()
    {
        await _repo.RecordTestResultAndUpdateStatsAsync(new TestRecord
        {
            RecId = "RESTORE-001",
            Sn = "SN-RESTORE",
            ModelName = "C3003-B3",
            TestValue = "OK",
            TestQ = 50
        });

        var audit = new AuditService(_factory);
        await audit.LogAsync("admin", "Administrator", "SaveModel", "C3003-B3", detail: "before backup");

        string backupDirectory = Path.Combine(_tempDir, "backup_restore");
        string backupPath = await _backup.BackupAsync(backupDirectory);

        var restore = new DatabaseRestoreService();
        var result = await restore.VerifyAsync(backupPath, Path.Combine(_tempDir, "restore"));

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, result.TestRecordCount);
        Assert.True(result.ModelCount >= 2);
        // 统一标定系数后只保留 Default 一套。
        Assert.True(result.CalibrationCount >= 1);
        Assert.Equal(1, result.AuditCount);
        Assert.True(File.Exists(result.RestoredPath));

        // 生产库未被替换或写入
        await using var db = _factory.CreateDbContext();
        Assert.Equal(1, await db.TestRecords.CountAsync());
        Assert.Equal(1, await db.TestRecords.CountAsync(x => x.RecId == "RESTORE-001"));
    }

    [Fact]
    public async Task RestoreVerification_ReportsReasonForCorruptBackup()
    {
        string directory = Path.Combine(_tempDir, "corrupt");
        Directory.CreateDirectory(directory);
        string backupPath = Path.Combine(directory, "OnlineTest_20261205_120000_000.db");
        await File.WriteAllBytesAsync(backupPath, new byte[] { 1, 2, 3, 4 });

        var restore = new DatabaseRestoreService();
        var result = await restore.VerifyAsync(backupPath, Path.Combine(_tempDir, "restore_corrupt"));

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.True(File.Exists(result.RestoredPath));
    }

    [Fact]
    public void ResolveDirectory_ResolvesAbsoluteRelativeAndDefaultAgainstDataRoot()
    {
        string absolute = Path.Combine(_tempDir, "backup-custom");
        Assert.Equal(absolute, DatabaseBackupService.ResolveDirectory(absolute, _tempDir));

        string relative = DatabaseBackupService.ResolveDirectory("Backup", _tempDir);
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "Backup")), relative);

        Assert.Equal(
            Path.GetFullPath(Path.Combine(_tempDir, "Backups")),
            DatabaseBackupService.ResolveDirectory(null, _tempDir));
    }

    [Fact]
    public async Task AutoBackup_SkipsWhenLatestIsFresh()
    {
        string dir = Path.Combine(_tempDir, "backup");
        string first = await _backup.BackupAsync(dir);

        string? second = await _backup.AutoBackupIfDueAsync(dir, 5, TimeSpan.FromHours(24));

        Assert.Null(second);
        Assert.True(File.Exists(first));
    }

    [Fact]
    public void Prune_KeepsRequestedCount()
    {
        string dir = Path.Combine(_tempDir, "prune");
        Directory.CreateDirectory(dir);

        for (int i = 0; i < 5; i++)
        {
            string path = Path.Combine(dir, $"OnlineTest_2026120{i}_120000_000.db");
            File.WriteAllText(path, "x");
            File.SetLastWriteTime(path, DateTime.Now.AddHours(-i));
        }

        int deleted = DatabaseBackupService.Prune(dir, 2);

        Assert.Equal(3, deleted);
        Assert.Equal(2, DatabaseBackupService.ListBackups(dir).Count);
    }

    [Fact]
    public async Task DeviceEvents_AddQueryClear()
    {
        await _repo.AddDeviceEventAsync(new DeviceEvent
        {
            Timestamp = DateTime.Now.AddMinutes(-3),
            Device = nameof(DeviceKind.Io),
            Kind = nameof(DeviceEventKind.Disconnected),
            Message = "first"
        });
        await _repo.AddDeviceEventAsync(new DeviceEvent
        {
            Timestamp = DateTime.Now.AddMinutes(-2),
            Device = nameof(DeviceKind.Pressure),
            Kind = nameof(DeviceEventKind.Error),
            Message = "second"
        });

        var latest = await _repo.QueryDeviceEventsAsync(1);
        Assert.Single(latest);
        Assert.Equal("second", latest[0].Message);

        int cleared = await _repo.ClearDeviceEventsAsync();
        Assert.Equal(2, cleared);
        Assert.Empty(await _repo.QueryDeviceEventsAsync(10));
    }

    [Fact]
    public void PruneRestoreCopies_KeepsNewestThree()
    {
        string root = Path.Combine(_tempDir, "restore_prune");
        Directory.CreateDirectory(root);

        for (int i = 0; i < 5; i++)
        {
            string dir = Path.Combine(root, $"Restore_2026120{i}_120000_000");
            Directory.CreateDirectory(dir);
            Directory.SetLastWriteTime(dir, DateTime.Now.AddHours(-i));
        }

        int deleted = DatabaseRestoreService.PruneRestoreCopies(root, 3);

        Assert.Equal(2, deleted);
        Assert.Equal(3, Directory.GetDirectories(root).Length);
    }

    [Fact]
    public async Task DeviceEventArchive_ExportsCsvWithEscaping()
    {
        await _repo.AddDeviceEventAsync(new DeviceEvent
        {
            Timestamp = DateTime.Now,
            Device = nameof(DeviceKind.Io),
            Kind = nameof(DeviceEventKind.Error),
            Message = "timeout, port 3"
        });

        var archive = new DeviceEventArchiveService(_repo);
        var result = await archive.ExportAsync(Path.Combine(_tempDir, "event_archive"));

        Assert.True(File.Exists(result.Path));
        string csv = await File.ReadAllTextAsync(result.Path);
        Assert.Contains("\"timeout, port 3\"", csv);
        Assert.Equal(1, result.Count);
    }

    [Fact]
    public async Task RestoreToProduction_ReplacesDatabaseAndCreatesPreRestoreCopy()
    {
        string backupDir = Path.Combine(_tempDir, "restore_prod_backup");
        string backupPath = await _backup.BackupAsync(backupDir);
        string productionPath = (await _backup.GetInfoAsync()).Path;

        await _repo.RecordTestResultAndUpdateStatsAsync(new TestRecord
        {
            RecId = "AFTER-BACKUP",
            Sn = "SN-AFTER",
            ModelName = "C3003-B3",
            TestValue = "OK"
        });

        var restore = new DatabaseRestoreService();
        var result = await restore.RestoreToProductionAsync(
            backupPath,
            productionPath,
            Path.Combine(_tempDir, "restore_prod_copy"),
            Path.Combine(_tempDir, "pre_restore"));

        Assert.True(result.Success, result.Error);
        Assert.True(File.Exists(result.PreRestorePath));

        await using var connection = new SqliteConnection($"Data Source={productionPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM testrecord WHERE RecId = 'AFTER-BACKUP';";
        Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task BackupAndRestore_KeepDatabaseAndAuditAnchorAsOneUnit()
    {
        string anchorPath = Path.Combine(_tempDir, "anchors", "audit-anchor.json");
        var anchorStore = new AuditAnchorStore(anchorPath);
        var audit = new AuditService(_factory, anchorStore);
        await audit.LogAsync("admin", "Administrator", AuditActions.SaveModel, "C3003-B3");

        var backup = new DatabaseBackupService(_factory, anchorStore);
        string backupPath = await backup.BackupAsync(Path.Combine(_tempDir, "anchored_backup"));
        string sidecar = DatabaseBackupService.GetAuditAnchorSidecarPath(backupPath);
        Assert.True(File.Exists(sidecar));

        await audit.LogAsync("admin", "Administrator", AuditActions.Login, "session");
        Assert.True((await new AuditIntegrityService(_factory, anchorStore).VerifyAsync()).Success);

        string productionPath = (await backup.GetInfoAsync()).Path;
        var restore = new DatabaseRestoreService(anchorStore);
        var restored = await restore.RestoreToProductionAsync(
            backupPath,
            productionPath,
            Path.Combine(_tempDir, "anchored_restore"),
            Path.Combine(_tempDir, "anchored_pre_restore"));

        Assert.True(restored.Success, restored.Error);
        var integrity = await new AuditIntegrityService(_factory, anchorStore).VerifyAsync();
        Assert.True(integrity.Success, integrity.Failure);
        Assert.Equal(1, integrity.Checked);
    }

    /// <summary>
    /// 锚定侧车读不出来时，备份本身仍然要能出（库文件是完整的）；
    /// 只是要给出降级说明，让调用方知道这份备份的完整性校验少了外部锚定。
    /// 以前的实现是抛异常 → 整份备份作废，用户只会看到「备份失败」。
    /// </summary>
    [Fact]
    public async Task Backup_WithUnreadableAnchor_StillProducesUsableBackupAndWarns()
    {
        string anchorPath = Path.Combine(_tempDir, "broken-anchor", "audit-anchor.json");
        Directory.CreateDirectory(Path.GetDirectoryName(anchorPath)!);
        File.WriteAllText(anchorPath, "{ this is not json ");

        var anchorStore = new AuditAnchorStore(anchorPath);
        var backup = new DatabaseBackupService(_factory, anchorStore);
        string dir = Path.Combine(_tempDir, "backup_no_anchor");
        string path = await backup.BackupAsync(dir);

        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);
        Assert.NotNull(backup.LastBackupWarning);
        // 界面文案走资源键，日志保留英文原文（这个键由界面侧负责本地化）
        Assert.Equal("BkpWarnAnchorUnreadable", backup.LastBackupWarningKey);
        Assert.False(string.IsNullOrWhiteSpace(backup.LastBackupWarningDetail));
        Assert.False(File.Exists(DatabaseBackupService.GetAuditAnchorSidecarPath(path)));

        // 缺侧车时校验只走库内链尾，不能因此判这份备份不可用
        var restore = new DatabaseRestoreService(anchorStore);
        var verification = await restore.VerifyAsync(path, Path.Combine(_tempDir, "verify_no_anchor"));
        Assert.True(verification.Success, verification.Error);
    }

    [Fact]
    public async Task AuditAnchorWrite_LeavesNoTempFilesBehind()
    {
        string anchorPath = Path.Combine(_tempDir, "anchors_tmp", "audit-anchor.json");
        var anchorStore = new AuditAnchorStore(anchorPath);
        await anchorStore.WriteAsync(new AuditAnchor(1, new string('a', 64), DateTime.Now));
        await anchorStore.WriteAsync(new AuditAnchor(2, new string('b', 64), DateTime.Now));

        var leftovers = Directory.GetFiles(Path.GetDirectoryName(anchorPath)!, "*.tmp");
        Assert.Empty(leftovers);
    }

    [Fact]
    public void LogTail_ReturnsLastLinesOnly()
    {
        string path = Path.Combine(_logDir, "app-20261205.log");
        File.WriteAllLines(path, Enumerable.Range(0, 1000).Select(i => $"line-{i}"));

        string tail = LogTailReader.ReadTail(path, 50);
        var lines = tail.Split(Environment.NewLine);

        Assert.Equal(50, lines.Length);
        Assert.Equal("line-950", lines[0]);
        Assert.Equal("line-999", lines[^1]);
    }

    [Fact]
    public async Task Diagnostics_ZipContainsExpectedEntries()
    {
        File.WriteAllText(Path.Combine(_logDir, "app-20261205.log"), "hello log");
        File.WriteAllText(Path.Combine(_logDir, "app-20261204.log"), "older log");

        await _repo.AddDeviceEventAsync(new DeviceEvent
        {
            Device = nameof(DeviceKind.Electric),
            Kind = nameof(DeviceEventKind.Reconnected),
            Message = "auto reconnect: ok, with comma"
        });

        string zipPath = await _diagnostics.ExportAsync(
            Path.Combine(_tempDir, "diag"), _logDir, "1.0.0");

        Assert.True(File.Exists(zipPath));

        using var zip = ZipFile.OpenRead(zipPath);
        var names = zip.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("system-info.txt", names);
        Assert.Contains("config.otspkg", names);
        Assert.Contains("device-events.csv", names);
        Assert.Contains(names, n => n.StartsWith("logs/", StringComparison.Ordinal));
        Assert.True(names.Count(n => n.StartsWith("logs/", StringComparison.Ordinal)) <= 2);

        // CSV 中的逗号必须被引号包住，否则 Excel 会错列
        var csv = zip.GetEntry("device-events.csv")!;
        using var reader = new StreamReader(csv.Open());
        string content = await reader.ReadToEndAsync();
        Assert.Contains("\"auto reconnect: ok, with comma\"", content);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
