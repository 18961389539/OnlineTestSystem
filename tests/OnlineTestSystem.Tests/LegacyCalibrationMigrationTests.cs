using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 旧库（仍只有 Amend3a/Amend3b 两套标定档）升级到统一标定系数：
/// 按当前全局试验电压挑选对应的一套复制为 Default，测试只使用 Default。
/// </summary>
public class LegacyCalibrationMigrationTests
{
    [Theory]
    [InlineData(230, 1.06, "Amend3a")]
    [InlineData(120, 1.11, "Amend3b")]
    public async Task Upgrade_FromTwoProfiles_CreatesBoxCalibrationProfiles_UsingLegacyMapping(
        double testVoltage, double expectedKp2, string sourceKey)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ots-cal-migrate-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={path}").Options;
        try
        {
            await using (var db = new AppDbContext(options))
            {
                // 只迁到上一版（Amend3a/Amend3b 仍存在），模拟旧库升级现场。
                await db.GetService<IMigrator>().MigrateAsync("20270102000000_AddLegacyVoltageSettings");
                // 旧库升级现场只关心 Amend 标定行；不再向旧 schema 写当前模型新增的 runtime_settings 列
                //（新增列由后续迁移 AddLegacyCurveFields / AddRpmSettings 负责）。
                _ = testVoltage;
                db.CalibrationProfiles.AddRange(
                    new CalibrationProfile { ProfileKey = "Amend3a", KP2 = 1.06, StandardVoltage = 223 },
                    new CalibrationProfile { ProfileKey = "Amend3b", KP2 = 1.11, StandardVoltage = 222 });
                await db.SaveChangesAsync();
            }

            await using (var db = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(db);

                var profiles = await db.CalibrationProfiles.AsNoTracking().ToListAsync();
                // 旧程序口径：Amend3a → B 箱（IEC62885-2），Amend3b → A 箱（ASTM F558）。
                var boxB = Assert.Single(profiles, x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
                var boxA = Assert.Single(profiles, x => x.ProfileKey == CalibrationProfile.BoxAProfileKey);
                Assert.Equal(1.06, boxB.KP2, 6);
                Assert.Equal(1.11, boxA.KP2, 6);
                // 旧行保留用于历史记录复现，但不再参与新测试。
                Assert.Contains(profiles, x => x.ProfileKey == sourceKey);

                var repo = new OnlineTestRepository(new Factory(options));
                var loadedB = await repo.GetCalibrationProfileAsync(TestBox.B);
                Assert.Equal(CalibrationProfile.BoxBProfileKey, loadedB.ProfileKey);
                Assert.Equal(1.06, loadedB.KP2, 6);
                var loadedA = await repo.GetCalibrationProfileAsync(TestBox.A);
                Assert.Equal(CalibrationProfile.BoxAProfileKey, loadedA.ProfileKey);
                Assert.Equal(1.11, loadedA.KP2, 6);
            }
        }
        finally
        {
            try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private sealed class Factory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
