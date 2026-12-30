using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>磁盘空间闸门：空间低于阈值时禁止开测，阈值 0 时不拦截。</summary>
public class DiskSpaceGuardTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ots_disk_{Guid.NewGuid():N}");
    private readonly TestDbFactory _factory;

    public DiskSpaceGuardTests()
    {
        Directory.CreateDirectory(_directory);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_directory, "disk.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    [Fact]
    public void Assess_BlocksWhenFreeSpaceBelowThreshold()
    {
        var guard = new DiskSpaceGuard(
            _factory,
            new PendingResultStore(Path.Combine(_directory, "pending")),
            long.MaxValue);

        var assessment = guard.Assess();

        Assert.False(assessment.CanStartTest);
        Assert.Equal("MsgDiskSpaceLow", assessment.BlockingReasonKey);
        Assert.Contains(assessment.Entries, x => x.IsLow);
    }

    [Fact]
    public void Assess_AllowsWhenThresholdDisabled()
    {
        var guard = new DiskSpaceGuard(
            _factory,
            new PendingResultStore(Path.Combine(_directory, "pending")),
            minimumFreeBytes: 0);

        var assessment = guard.Assess();

        Assert.True(assessment.CanStartTest);
        Assert.Null(assessment.BlockingReasonKey);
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