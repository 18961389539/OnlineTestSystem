using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class DatabaseMaintenanceServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;
    private readonly DatabaseBackupService _backup;

    public DatabaseMaintenanceServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_maint_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "maintenance.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _repo = new OnlineTestRepository(_factory);
        _backup = new DatabaseBackupService(_factory);
    }

    [Fact]
    public async Task RunOnce_CreatesBackupInConfiguredDirectoryThenSkipsUntilDue()
    {
        string backupDir = Path.Combine(_tempDir, "custom-backup");
        var settings = await _repo.GetRuntimeSettingsAsync();
        settings.AutoBackup = true;
        settings.BackupRetention = 3;
        settings.BackupDirectory = backupDir;
        await _repo.SaveRuntimeSettingsAsync(settings);

        var service = new DatabaseMaintenanceService(
            _backup, _repo, TimeSpan.FromMilliseconds(50), TimeSpan.FromHours(24), _tempDir);

        string? first = await service.RunOnceAsync();
        Assert.NotNull(first);
        Assert.True(File.Exists(first));
        Assert.Single(DatabaseBackupService.ListBackups(backupDir));

        string? second = await service.RunOnceAsync();
        Assert.Null(second);

        settings = await _repo.GetRuntimeSettingsAsync();
        settings.AutoBackup = false;
        await _repo.SaveRuntimeSettingsAsync(settings);
        Assert.Null(await service.RunOnceAsync());

        await service.DisposeAsync();
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}