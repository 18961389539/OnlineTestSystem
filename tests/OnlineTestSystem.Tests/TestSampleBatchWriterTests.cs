using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>采样明细专用写入器：多批 SQL、专用绑定、参与调用方事务（回滚不落库）。</summary>
public class TestSampleBatchWriterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_sample_writer_{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly TestDbFactory _factory;

    public TestSampleBatchWriterTests()
    {
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "samples.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task WriteAsync_MultiRowBatchesAndTailBatch_BindEveryColumn()
    {
        var samples = Enumerable.Range(0, 13).Select(i => new TestSample
        {
            RunRecId = "BATCH-MULTI",
            Step = "OPEN",
            Sequence = i + 1,
            Stage = i % 2 == 0 ? "Stability" : "Formal",
            ElapsedMs = i * 25L,
            VoltageV = i % 3 == 0 ? null : 220.5,
            CurrentA = 3.45,
            PowerW = 600 + i,
            VacuumKpa = i % 4 == 0 ? null : 10.25,
            Quality = i == 6 ? "Abnormal" : "Ok",
            QualityReason = i == 6 ? "StabilityTimeout" : string.Empty,
            Discarded = i == 6,
            ProcessedPowerW = 700 + i,
            DataQualityFlags = i == 6 ? "Spike" : string.Empty,
            SampledAt = new DateTime(2026, 12, 30, 9, 0, 0).AddMilliseconds(i * 25)
        }).ToList();

        PreparedSampleBatch batch = TestSampleBatchWriter.Prepare(samples);
        await using (var connection = new SqliteConnection($"Data Source={_dbPath}"))
        {
            await connection.OpenAsync();
            await using var tx = await connection.BeginTransactionAsync();
            await TestSampleBatchWriter.WriteAsync(connection, tx, batch, batchSize: 5);
            await tx.CommitAsync();
        }

        await using var db = await _factory.CreateDbContextAsync();
        var rows = await db.TestSamples.AsNoTracking().OrderBy(x => x.Sequence).ToListAsync();
        Assert.Equal(13, rows.Count);
        Assert.All(rows, r => Assert.Equal("BATCH-MULTI", r.RunRecId));
        Assert.Null(rows.Single(x => x.Sequence == 1).VoltageV);
        Assert.Null(rows.Single(x => x.Sequence == 1).VacuumKpa);
        Assert.Equal(706, rows.Single(x => x.Sequence == 7).ProcessedPowerW);
        Assert.True(rows.Single(x => x.Sequence == 7).Discarded);
        Assert.Equal("Spike", rows.Single(x => x.Sequence == 7).DataQualityFlags);
        Assert.Equal(600 + 12, rows.Single(x => x.Sequence == 13).PowerW);
        Assert.Equal(new DateTime(2026, 12, 30, 9, 0, 0).AddMilliseconds(12 * 25),
            rows.Single(x => x.Sequence == 13).SampledAt);
    }

    [Fact]
    public async Task WriteAsync_RollbackLeavesNoPartialSamples()
    {
        var samples = Enumerable.Range(0, 8).Select(i => new TestSample
        {
            RunRecId = "BATCH-ROLLBACK",
            Step = "OPEN",
            Sequence = i + 1,
            ElapsedMs = i * 25L,
            SampledAt = new DateTime(2026, 12, 30, 9, 0, 0)
        }).ToList();
        PreparedSampleBatch batch = TestSampleBatchWriter.Prepare(samples);

        await using (var connection = new SqliteConnection($"Data Source={_dbPath}"))
        {
            await connection.OpenAsync();
            await using (var tx = await connection.BeginTransactionAsync())
            {
                await TestSampleBatchWriter.WriteAsync(connection, tx, batch, batchSize: 3);
                await tx.RollbackAsync();
            }
        }

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(0, await db.TestSamples.CountAsync());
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
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
