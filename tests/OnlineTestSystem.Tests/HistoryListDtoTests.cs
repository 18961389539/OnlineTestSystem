using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 历史列表轻量 DTO 验收：列表 SQL 不读取大 JSON 字段、默认分页 200、
/// 详情/导出按记录号补齐完整记录。
/// </summary>
public class HistoryListDtoTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqlCaptureInterceptor _sql = new();
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public HistoryListDtoTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_hist_dto_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "history.db")}")
            .AddInterceptors(_sql)
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task ListPage_SelectsOnlyDisplayColumns_AndSkipsLargeJsonFields()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        string largeJson = new('J', 20_000);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.AddRange(
                Row("R1", start, "OK", 50, largeJson),
                Row("R2", start.AddMinutes(1), "NG", 70, largeJson));
            await db.SaveChangesAsync();
        }

        _sql.Clear();
        var page = await _repo.QueryRecordsPageAsync(new HistoryRecordQuery(
            FromInclusive: start.Date,
            ToExclusive: start.Date.AddDays(1)));

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.Records.Count);
        var first = Assert.Single(page.Records, x => x.RecId == "R1");
        Assert.Equal("SN-R1", first.Sn);
        Assert.Equal("HIST-DTO", first.ModelName);
        Assert.Equal("OK", first.TestValue);
        Assert.Equal(50, first.TestQ);
        Assert.Equal(400, first.TestOpenPower);
        Assert.Equal(2, first.TestOpenCurrent);
        Assert.Equal(10, first.TestVacuum);
        Assert.Equal("L/s", first.Unit);

        // 列表查询（含统计聚合）不得出现大字段列名。
        Assert.DoesNotContain(_sql.Commands, sql =>
            sql.Contains("SpecSnapshotJson", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("SamplePointsJson", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("OperatorUserName", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("ReportNo", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("EnvTempC", StringComparison.OrdinalIgnoreCase));
        // 确认列表投影确实包含表格显示的测量列。
        Assert.Contains(_sql.Commands, sql =>
            sql.Contains("TestQ", StringComparison.OrdinalIgnoreCase)
            && sql.Contains("TestOpenPower", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DefaultPageSize_Is200_AndCustomPageSizesRespectSkip()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var rows = Enumerable.Range(0, 260)
                .Select(i => Row($"D{i:D4}", start.AddSeconds(i), "OK", 50, "{}"));
            db.TestRecords.AddRange(rows);
            await db.SaveChangesAsync();
        }

        var query = new HistoryRecordQuery(
            FromInclusive: start.Date,
            ToExclusive: start.Date.AddDays(1));
        var first = await _repo.QueryRecordsPageAsync(query);
        Assert.Equal(260, first.TotalCount);
        Assert.Equal(200, first.Records.Count);

        var tail = await _repo.QueryRecordsPageAsync(query, maxRows: 200, skipRows: 200);
        Assert.Equal(60, tail.Records.Count);

        var small = await _repo.QueryRecordsPageAsync(query, maxRows: 100, skipRows: 0);
        Assert.Equal(100, small.Records.Count);
        var big = await _repo.QueryRecordsPageAsync(query, maxRows: 500, skipRows: 0);
        Assert.Equal(260, big.Records.Count);
    }

    [Fact]
    public async Task FullRecordLoading_ReturnsCompleteRecordForDetailAndExport()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        string snapshot = "{\"full\":\"snapshot-payload\"}";
        string samples = new('S', 4096);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var record = Row("FULL-1", start, "OK", 50.5, snapshot);
            record.SamplePointsJson = samples;
            record.OperatorUserName = "operator-1";
            db.TestRecords.Add(record);
            await db.SaveChangesAsync();
        }

        var detail = await _repo.GetRecordByRecIdAsync("FULL-1");
        Assert.NotNull(detail);
        Assert.Equal(snapshot, detail!.SpecSnapshotJson);
        Assert.Equal(samples, detail.SamplePointsJson);
        Assert.Equal("operator-1", detail.OperatorUserName);
        Assert.Equal(50.5, detail.TestQ);

        var batch = await _repo.GetRecordsByRecIdsAsync(new[] { "FULL-1", "MISSING" });
        var full = Assert.Single(batch.Values);
        Assert.Equal("FULL-1", full.RecId);
        Assert.Equal(snapshot, full.SpecSnapshotJson);
    }

    private static TestRecord Row(string id, DateTime time, string value, double q, string snapshot) => new()
    {
        RecId = id,
        Sn = "SN-" + id,
        ModelName = "HIST-DTO",
        LineNum = 1,
        AddTime = time,
        TestValue = value,
        TestQ = q,
        TestOpenPower = 400,
        TestOpenCurrent = 2,
        TestVacuum = 10,
        Unit = "L/s",
        SpecSnapshotJson = snapshot
    };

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

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();

        public void Clear() => Commands.Clear();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
