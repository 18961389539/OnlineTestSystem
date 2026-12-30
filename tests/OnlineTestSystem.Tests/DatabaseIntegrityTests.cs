using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>生产库完整性检查与维护指标。</summary>
public class DatabaseIntegrityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ots_integrity_{Guid.NewGuid():N}");
    private readonly TestDbFactory _factory;

    public DatabaseIntegrityTests()
    {
        Directory.CreateDirectory(_directory);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_directory, "integrity.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task IntegrityCheck_ReportsOkAndTableCounts()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.Add(new TestRecord
            {
                RecId = "I-1", Sn = "SN-I", ModelName = "C3003-B3",
                AddTime = DateTime.Today.AddHours(9), TestValue = "OK"
            });
            await db.SaveChangesAsync();
        }

        var service = new DatabaseIntegrityService(_factory);
        var result = await service.CheckAsync();

        Assert.True(result.Success, result.Error);
        Assert.True(result.IntegrityOk);
        Assert.Equal(0, result.ForeignKeyViolations);
        Assert.Equal(1, result.TestRecordCount);
        Assert.True(result.AuditEntryCount >= 0);
    }

    [Fact]
    public async Task Metrics_ReturnsTodayAndThirtyDayCounts()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.AddRange(
                new TestRecord { RecId = "M-TODAY", Sn = "S1", ModelName = "M", AddTime = DateTime.Today.AddHours(10) },
                new TestRecord { RecId = "M-OLD", Sn = "S2", ModelName = "M", AddTime = DateTime.Today.AddDays(-10) },
                new TestRecord { RecId = "M-ANCIENT", Sn = "S3", ModelName = "M", AddTime = DateTime.Today.AddDays(-90) });
            await db.SaveChangesAsync();
        }

        var metrics = await new DatabaseIntegrityService(_factory).GetMetricsAsync();

        Assert.Equal(3, metrics.TotalRecords);
        Assert.Equal(1, metrics.TodayNewRecords);
        Assert.Equal(2, metrics.Last30DaysRecords);
        Assert.NotNull(metrics.OldestRecordTime);
        Assert.NotNull(metrics.LatestRecordTime);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(CreateDbContext());
    }
}