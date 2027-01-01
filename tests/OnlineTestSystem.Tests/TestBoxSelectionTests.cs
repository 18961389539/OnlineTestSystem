using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 配方测试箱型选择（IEC62885-2 B 箱 / ASTM F558 A 箱）与按箱型标定档读写。
/// </summary>
public class TestBoxSelectionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_testbox_{Guid.NewGuid():N}");

    [Theory]
    [InlineData(null, TestStandard.CN, TestBox.B)]
    [InlineData("", TestStandard.EU, TestBox.B)]
    [InlineData("", TestStandard.US, TestBox.A)]
    [InlineData("Amend3a", TestStandard.US, TestBox.B)]
    [InlineData("Amend3b", TestStandard.CN, TestBox.A)]
    [InlineData("Default", TestStandard.US, TestBox.B)]
    [InlineData("BoxA", TestStandard.CN, TestBox.A)]
    [InlineData("BoxB", TestStandard.US, TestBox.B)]
    public void ResolveBox_UsesExplicitBoxKeyThenLegacyKeyThenStandard(
        string? key, TestStandard standard, TestBox expected)
    {
        var model = new VacuumModelSetting { CalibrationProfileKey = key ?? string.Empty, Standard = standard };
        Assert.Equal(expected, TestBoxes.ResolveBox(model));
    }

    [Fact]
    public async Task Repository_SeedsBothBoxes_AndSavesIndependently()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "box.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        await using (var db = factory.CreateDbContext())
            await DatabaseInitializer.InitializeAsync(db);

        var repo = new OnlineTestRepository(factory);
        var (boxB, boxA) = await repo.GetCalibrationProfilesAsync();
        Assert.Equal(CalibrationProfile.BoxBProfileKey, boxB.ProfileKey);
        Assert.Equal(CalibrationProfile.BoxAProfileKey, boxA.ProfileKey);

        boxA.KP2 = 2.5;
        boxA.HoleFactorsJson = "[]";
        await repo.SaveCalibrationProfileAsync(boxA);

        var (reloadedB, reloadedA) = await repo.GetCalibrationProfilesAsync();
        Assert.Equal(1.0, reloadedB.KP2, 6);
        Assert.Equal(2.5, reloadedA.KP2, 6);
        Assert.Equal(CalibrationProfile.BoxAProfileKey, reloadedA.ProfileKey);
    }

    [Fact]
    public async Task ConfigPackage_RoundTripsBothBoxCalibrations()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "box_pkg.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        await using (var db = factory.CreateDbContext())
            await DatabaseInitializer.InitializeAsync(db);

        var repo = new OnlineTestRepository(factory);
        var (_, boxA) = await repo.GetCalibrationProfilesAsync();
        boxA.KP2 = 3.3;
        await repo.SaveCalibrationProfileAsync(boxA);

        var service = new ConfigPackageService(factory);
        var package = await service.BuildAsync("test");
        Assert.Equal(2, package.Calibrations.Count);
        Assert.Contains(package.Calibrations, c => c.ProfileKey == CalibrationProfile.BoxBProfileKey);
        Assert.Contains(package.Calibrations, c => c.ProfileKey == CalibrationProfile.BoxAProfileKey && Math.Abs(c.KP2 - 3.3) < 1e-6);

        // 改回默认值后再导入，应恢复 B/A 各自的值
        boxA = (await repo.GetCalibrationProfilesAsync()).BoxA;
        boxA.KP2 = 1.0;
        await repo.SaveCalibrationProfileAsync(boxA);
        await service.ImportAsync(package, ConfigImportScope.Calibration, Path.Combine(_tempDir, "backup"), "test");

        var (_, restoredA) = await repo.GetCalibrationProfilesAsync();
        Assert.Equal(3.3, restoredA.KP2, 6);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new AppDbContext(options));
    }
}
