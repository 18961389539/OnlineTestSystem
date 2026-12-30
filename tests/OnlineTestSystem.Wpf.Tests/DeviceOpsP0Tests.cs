using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class DeviceOpsP0Tests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task SensitiveActions_AreBlockedWhenPermissionDenied()
        => ui.RunAsync(async () =>
        {
            await using var hardware = new HardwareManager();
            var engine = new TestEngine(hardware.IO, hardware.Pressure, hardware.Electric, hardware.TempHumi, hardware.PowerSupply, hardware.AcPowerSource);
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var monitor = new DeviceHealthMonitor(hardware, engine, repo);
            var backup = new DatabaseBackupService(factory);
            var diagnostics = new DiagnosticsExporter(repo, new ConfigPackageService(factory), backup);

            using var viewModel = new DeviceOpsViewModel(repo, hardware, engine, monitor, backup, diagnostics);
            int checks = 0;
            viewModel.EnsureAdminUnlocked = () =>
            {
                checks++;
                return false;
            };

            await viewModel.RunSelfTestCommand.ExecuteAsync(null);
            await viewModel.BackupNowCommand.ExecuteAsync(null);
            await viewModel.VerifyRestoreCommand.ExecuteAsync(null);
            await viewModel.ExportDiagnosticsCommand.ExecuteAsync(null);
            await viewModel.ReconnectCommand.ExecuteAsync(viewModel.Devices[0]);

            Assert.Equal(5, checks);
            await monitor.DisposeAsync();
        });

    [Fact]
    public Task BackupNow_UsesSavedRetentionInsteadOfUnsavedUiValue()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_ops_p0_{Guid.NewGuid():N}");
            string backupDir = Path.Combine(tempDir, "backup");
            Directory.CreateDirectory(backupDir);

            try
            {
                var options = new DbContextOptionsBuilder<AppDbContext>()
                    .UseSqlite($"Data Source={Path.Combine(tempDir, "ops.db")}")
                    .Options;
                var factory = new TestDbFactory(options);
                using (var db = factory.CreateDbContext())
                    await DatabaseInitializer.InitializeAsync(db);

                var repo = new OnlineTestRepository(factory);
                var settings = await repo.GetRuntimeSettingsAsync();
                settings.BackupRetention = 2;
                settings.BackupDirectory = backupDir;
                await repo.SaveRuntimeSettingsAsync(settings);

                for (int i = 0; i < 4; i++)
                {
                    string path = Path.Combine(backupDir, $"OnlineTest_2026120{i}_120000_000.db");
                    await File.WriteAllTextAsync(path, "old");
                    File.SetLastWriteTime(path, DateTime.Now.AddHours(-i - 1));
                }

                await using var hardware = new HardwareManager();
                var engine = new TestEngine(hardware.IO, hardware.Pressure, hardware.Electric, hardware.TempHumi, hardware.PowerSupply, hardware.AcPowerSource);
                var monitor = new DeviceHealthMonitor(hardware, engine, repo);
                var backup = new DatabaseBackupService(factory);
                var diagnostics = new DiagnosticsExporter(repo, new ConfigPackageService(factory), backup);

                using var viewModel = new DeviceOpsViewModel(repo, hardware, engine, monitor, backup, diagnostics);
                viewModel.EnsureAdminUnlocked = () => true;
                viewModel.BackupDirectory = backupDir;
                viewModel.BackupRetention = 99; // 未保存的界面值，不应参与清理

                await viewModel.BackupNowCommand.ExecuteAsync(null);

                Assert.Equal(2, DatabaseBackupService.ListBackups(backupDir).Count);
                await monitor.DisposeAsync();
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    /// <summary>权限与保留份数测试不落库；命令在权限检查后立即返回。</summary>
    private sealed class InMemoryDbFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options;

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}