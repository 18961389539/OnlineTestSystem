using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class DemoDataServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly DemoDataService _service;
    private readonly QualityStatisticsService _statistics;

    public DemoDataServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_demo_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "demo.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _service = new DemoDataService(_factory);
        _statistics = new QualityStatisticsService(_factory);
    }

    [Fact]
    public async Task Generate_CreatesDemoRecordsWithSnapshotsAndMixedResults()
    {
        var result = await _service.GenerateAsync(new DemoDataOptions(Days: 3, RecordsPerDay: 20, Seed: 42));

        Assert.True(result.Records >= 60);
        Assert.True(result.Ok > 0);
        Assert.True(result.Ng > 0);
        Assert.True(result.Retests > 0);

        await using var db = await _factory.CreateDbContextAsync();
        var records = await db.TestRecords.AsNoTracking().OrderBy(x => x.AddTime).ToListAsync();
        Assert.Equal(result.Records, records.Count);

        var builder = new TestReportDataBuilder();
        foreach (var record in records)
        {
            Assert.StartsWith(DemoDataService.SnPrefix, record.Sn);

            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            Assert.NotNull(snapshot);
            Assert.Contains("Open", snapshot!.Steps);
            Assert.Contains("Eta1", snapshot.Steps);
            Assert.Contains("Vac", snapshot.Steps);

            var items = builder.BuildMeasuredItems(record);
            bool hasNgItem = items.Any(x => x.Status == JudgementStatus.Ng);
            Assert.Equal(string.Equals(record.TestValue, "NG", StringComparison.OrdinalIgnoreCase), hasNgItem);
        }
    }

    [Fact]
    public async Task Generate_ProducesDataReadableByQualityStatistics()
    {
        await _service.GenerateAsync(new DemoDataOptions(Days: 7, RecordsPerDay: 30, Seed: 7));

        var summary = await _statistics.BuildAsync(
            new QualityQuery(DateTime.Today.AddDays(-6), DateTime.Today));

        Assert.True(summary.HasData);
        Assert.True(summary.Ok > 0);
        Assert.True(summary.Ng > 0);
        Assert.NotEmpty(summary.NgReasons);
        // DEMO- 前缀属于模拟/演示数据：产量与 NG 原因可用于演示，
        // 但不得混入正式过程能力计算（见 QualityRecordData.ClassifyProcessData）。
        Assert.Empty(summary.Capability);
        Assert.Equal(0, summary.DataHealth.CapabilitySeries);
        Assert.True(summary.Takt.SampleCount > 0);
    }

    [Fact]
    public async Task Generate_ClampsInvalidRanges()
    {
        var result = await _service.GenerateAsync(new DemoDataOptions(Days: 0, RecordsPerDay: 0, Seed: 1));

        Assert.True(result.Records >= 1);
        Assert.True(result.From <= result.To);
    }

    [Fact]
    public async Task Clear_RemovesOnlyDemoRecords()
    {
        await _service.GenerateAsync(new DemoDataOptions(Days: 2, RecordsPerDay: 5, Seed: 3));

        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.Add(new TestRecord
            {
                RecId = "REAL-0000000000001",
                Sn = "REAL-SN-1",
                ModelName = "C3003-B3",
                TestValue = "OK",
                AddTime = DateTime.Today.AddHours(7)
            });
            await db.SaveChangesAsync();
        }

        int removed = await _service.ClearAsync();

        Assert.True(removed > 0);
        await using var verifyDb = await _factory.CreateDbContextAsync();
        Assert.False(await verifyDb.TestRecords.AnyAsync(x => x.Sn.StartsWith(DemoDataService.SnPrefix)));
        Assert.True(await verifyDb.TestRecords.AnyAsync(x => x.Sn == "REAL-SN-1"));

        var info = await _service.GetInfoAsync();
        Assert.False(info.HasData);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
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