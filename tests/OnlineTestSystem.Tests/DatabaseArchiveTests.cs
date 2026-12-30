using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>按月归档、按时间范围恢复与幂等性。</summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class DatabaseArchiveTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ots_archive_{Guid.NewGuid():N}");
    private readonly TestDbFactory _factory;

    public DatabaseArchiveTests()
    {
        Directory.CreateDirectory(_directory);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_directory, "prod.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task ArchiveMonth_MovesOnlyCompletedMonth_AndRestoreIsIdempotent()
    {
        DateTime monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        DateTime monthEnd = monthStart.AddMonths(1);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            for (int i = 0; i < 3; i++)
            {
                db.TestRecords.Add(new TestRecord
                {
                    RecId = $"A-{i}",
                    Sn = $"SN-A-{i}",
                    ModelName = "C3003-B3",
                    AddTime = monthStart.AddDays(3).AddMinutes(i),
                    TestValue = "OK"
                });
            }
            for (int i = 0; i < 2; i++)
            {
                db.TestRecords.Add(new TestRecord
                {
                    RecId = $"T-{i}",
                    Sn = $"SN-T-{i}",
                    ModelName = "C3003-B3",
                    AddTime = DateTime.Today.AddHours(8 + i),
                    TestValue = "OK"
                });
            }
            await db.SaveChangesAsync();
        }

        var service = new DatabaseArchiveService(
            _factory, new DatabaseBackupService(_factory), Path.Combine(_directory, "archives"));

        var preview = await service.PreviewMonthAsync(monthStart);
        Assert.True(preview.MonthIsComplete);
        Assert.Equal(3, preview.RecordCount);

        var result = await service.ArchiveMonthAsync(
            monthStart, Path.Combine(_directory, "backup"), deleteAfterArchive: true);

        Assert.True(result.Success, result.Error);
        Assert.Equal(3, result.ArchivedRecords);
        Assert.Equal(3, result.DeletedRecords);
        Assert.True(File.Exists(result.ArchivePath));
        Assert.True(File.Exists(result.SafetyBackupPath));

        Assert.Equal(2, await CountAsync());

        var restore = await service.RestoreRangeAsync(result.ArchivePath!, monthStart, monthEnd);
        Assert.True(restore.Success, restore.Error);
        Assert.Equal(3, restore.Inserted);

        var second = await service.RestoreRangeAsync(result.ArchivePath!, monthStart, monthEnd);
        Assert.True(second.Success, second.Error);
        Assert.Equal(0, second.Inserted);
        Assert.Equal(5, await CountAsync());
        Assert.Single(service.ListArchives());
    }

    [Fact]
    public async Task ArchiveMonth_WithKeepSource_DoesNotDeleteProductionRecords()
    {
        DateTime monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.Add(new TestRecord
            {
                RecId = "K-1",
                Sn = "SN-K",
                ModelName = "C3003-B3",
                AddTime = monthStart.AddDays(1),
                TestValue = "OK"
            });
            await db.SaveChangesAsync();
        }

        var service = new DatabaseArchiveService(
            _factory, new DatabaseBackupService(_factory), Path.Combine(_directory, "archives"));
        var result = await service.ArchiveMonthAsync(
            monthStart, Path.Combine(_directory, "backup"), deleteAfterArchive: false);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, result.ArchivedRecords);
        Assert.Equal(0, result.DeletedRecords);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task PreviewMonth_ForCurrentMonth_IsRejectedAsIncomplete()
    {
        var service = new DatabaseArchiveService(
            _factory, new DatabaseBackupService(_factory), Path.Combine(_directory, "archives"));
        var currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        var preview = await service.PreviewMonthAsync(currentMonth);

        Assert.False(preview.MonthIsComplete);
        Assert.Equal(0, preview.RecordCount);
    }

    private async Task<int> CountAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.TestRecords.CountAsync();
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