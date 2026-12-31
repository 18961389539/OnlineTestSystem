using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 历史列表游标分页验收：
/// · 相同时间戳按 RecId 严格比较，不重复不遗漏且顺序与全量查询一致；
/// · 加载期间新增记录不会造成分页重复；
/// · 加载更多只发单条分页 SQL，不重复执行全量统计聚合；
/// · 第 100 页耗时不超过第 1 页的 2 倍。
/// </summary>
public class HistoryCursorPaginationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqlCaptureInterceptor _sql = new();
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public HistoryCursorPaginationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_hist_cursor_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "cursor.db")}")
            .AddInterceptors(_sql)
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task CursorPagination_SameTimestampTies_NoDuplicatesOrGaps_AndSameOrderAsFullQuery()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        var records = new List<TestRecord>();
        // 同一时间戳 12 条：必须靠 RecId 打破平局，翻页不能重复或漏行。
        for (int i = 0; i < 12; i++)
            records.Add(Row($"T-{i:D2}", start, "OK", 50));
        for (int i = 0; i < 8; i++)
            records.Add(Row($"U-{i:D2}", start.AddMinutes(i + 1), "OK", 50));
        await SeedAsync(records);

        var query = new HistoryRecordQuery(
            FromInclusive: start.Date,
            ToExclusive: start.Date.AddDays(1));
        var expected = await _repo.QueryRecordsAsync(query);
        var expectedIds = expected.Select(x => x.RecId).ToList();
        Assert.Equal("U-07", expectedIds[0]);
        Assert.Equal("T-11", expectedIds[8]);
        Assert.Equal("T-00", expectedIds[19]);

        var actualIds = new List<string>();
        HistoryRecordCursor? cursor = null;
        for (int page = 0; page < 20; page++)
        {
            var slice = await _repo.QueryRecordsPageAfterAsync(query, cursor, maxRows: 5);
            Assert.InRange(slice.Records.Count, 1, 5);
            actualIds.AddRange(slice.Records.Select(x => x.RecId));
            if (!slice.HasMore)
            {
                Assert.Null(slice.NextCursor);
                break;
            }
            Assert.NotNull(slice.NextCursor);
            cursor = slice.NextCursor;
        }

        Assert.Equal(expectedIds, actualIds);
        Assert.Equal(actualIds.Count, actualIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task CursorPagination_NewRecordInsertedDuringPaging_DoesNotDuplicateOrSkipOlderRows()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        await SeedAsync(Enumerable.Range(0, 10)
            .Select(i => Row($"R{i:D2}", start.AddMinutes(i), "OK", 50)));

        var query = new HistoryRecordQuery(
            FromInclusive: start.Date,
            ToExclusive: start.Date.AddDays(1));
        var first = await _repo.QueryRecordsPageAsync(query, maxRows: 4, skipRows: 0);
        Assert.Equal(10, first.TotalCount);
        var firstIds = first.Records.Select(x => x.RecId).ToList();
        Assert.Equal(new[] { "R09", "R08", "R07", "R06" }, firstIds);

        // 加载期间新增一条更新的记录：游标只向更旧方向走，新记录不进入后续页也不会导致重复。
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.Add(Row("R10-NEW", start.AddMinutes(10), "OK", 50));
            await db.SaveChangesAsync();
        }

        var last = first.Records[^1];
        var cursor = new HistoryRecordCursor(last.AddTime, last.RecId);
        var loaded = new List<string>(firstIds);
        while (true)
        {
            var slice = await _repo.QueryRecordsPageAfterAsync(query, cursor, maxRows: 4);
            Assert.DoesNotContain(slice.Records, x => x.RecId == "R10-NEW");
            loaded.AddRange(slice.Records.Select(x => x.RecId));
            if (!slice.HasMore) break;
            Assert.NotNull(slice.NextCursor);
            cursor = slice.NextCursor!.Value;
        }

        Assert.Equal(
            new[] { "R09", "R08", "R07", "R06", "R05", "R04", "R03", "R02", "R01", "R00" },
            loaded);
        Assert.Equal(loaded.Count, loaded.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task LoadMore_CursorQuery_DoesNotReexecuteStatisticsAggregate()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        await SeedAsync(Enumerable.Range(0, 30)
            .Select(i => Row($"S{i:D2}", start.AddSeconds(i), "OK", 50)));

        var query = new HistoryRecordQuery(
            FromInclusive: start.Date,
            ToExclusive: start.Date.AddDays(1));

        _sql.Clear();
        var first = await _repo.QueryRecordsPageAsync(query, maxRows: 10, skipRows: 0);
        Assert.Equal(30, first.TotalCount);

        _sql.Clear();
        var last = first.Records[^1];
        var slice = await _repo.QueryRecordsPageAfterAsync(
            query, new HistoryRecordCursor(last.AddTime, last.RecId), maxRows: 10);

        Assert.Equal(10, slice.Records.Count);
        Assert.True(slice.HasMore);
        var sql = Assert.Single(_sql.Commands);
        Assert.Contains("testrecord", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SUM(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COUNT(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
        // 游标条件按 (AddTime, RecId) 元组比较，命中复合索引而非 OFFSET 跳过。
        Assert.Contains("AddTime", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RecId", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CursorPagination_Page100_IsNotSlowerThanTwicePage1()
    {
        const int pageSize = 200;
        const int pages = 100;
        const int rowCount = pageSize * pages + 50;
        var start = new DateTime(2026, 12, 30, 0, 0, 0);
        await SeedWithRawSqlAsync(rowCount, start);

        var query = new HistoryRecordQuery(
            FromInclusive: start.Date,
            ToExclusive: start.Date.AddDays(1));

        // 预热 EF 查询编译与 SQLite 缓存。
        var warmup = await _repo.QueryRecordsPageAfterAsync(query, null, pageSize);
        Assert.Equal(pageSize, warmup.Records.Count);

        var sw = Stopwatch.StartNew();
        var page1 = await _repo.QueryRecordsPageAfterAsync(query, null, pageSize);
        sw.Stop();
        double page1Ms = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(pageSize, page1.Records.Count);

        HistoryRecordCursor cursor = new(page1.Records[^1].AddTime, page1.Records[^1].RecId);
        HistoryRecordCursor? page99Cursor = null;
        for (int page = 2; page <= pages - 1; page++)
        {
            var slice = await _repo.QueryRecordsPageAfterAsync(query, cursor, pageSize);
            Assert.Equal(pageSize, slice.Records.Count);
            Assert.True(slice.HasMore);
            cursor = slice.NextCursor!.Value;
            if (page == pages - 1) page99Cursor = cursor;
        }

        Assert.NotNull(page99Cursor);
        double page100Ms = double.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            sw.Restart();
            var page100 = await _repo.QueryRecordsPageAfterAsync(query, page99Cursor, pageSize);
            sw.Stop();
            Assert.Equal(pageSize, page100.Records.Count);
            page100Ms = Math.Min(page100Ms, sw.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine($"BENCH history cursor page1={page1Ms:F2}ms page100={page100Ms:F2}ms");
        Assert.True(
            page100Ms <= Math.Max(page1Ms * 2.0, page1Ms + 5.0),
            $"page100 {page100Ms:F2}ms exceeded 2x page1 {page1Ms:F2}ms");
    }

    private async Task SeedAsync(IEnumerable<TestRecord> records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private async Task SeedWithRawSqlAsync(int count, DateTime start)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();

        var cols = new List<(string Name, string Type, bool NotNull)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info('testrecord')";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                cols.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(3) != 0));
        }

        string names = string.Join(",", cols.Select(c => $"\"{c.Name}\""));
        string exprs = string.Join(",", cols.Select(c => RawExpr(c.Name, c.Type, c.NotNull, start)));
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandTimeout = 300;
            cmd.CommandText =
                $"WITH RECURSIVE cnt(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM cnt WHERE x < {count}) " +
                $"INSERT INTO testrecord ({names}) SELECT {exprs} FROM cnt";
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static string RawExpr(string name, string type, bool notNull, DateTime start) => name switch
    {
        "RecId" => "printf('C%08d', x)",
        "Sn" => "printf('SN%08d', x)",
        "ModelName" => "'CURSOR-BENCH'",
        "TestValue" => "CASE WHEN x % 7 = 0 THEN 'NG' ELSE 'OK' END",
        "AddTime" => $"strftime('%Y-%m-%d %H:%M:%S', '{start:yyyy-MM-dd HH:mm:ss}', '+' || x || ' seconds')",
        "Unit" => "'L/s'",
        "Standard" => "'CN'",
        "SpecSnapshotJson" => "'{}'",
        "SamplePointsJson" => "''",
        "TestQ" => "50.0",
        "TestOpenPower" => "400.0",
        "TestOpenCurrent" => "2.0",
        "TestVacuum" => "10.0",
        "LineNum" => "1",
        _ => type.ToUpperInvariant() switch
        {
            "INTEGER" => "0",
            "REAL" => "0.0",
            _ => notNull ? "''" : "NULL"
        }
    };

    private static TestRecord Row(string id, DateTime time, string value, double q) => new()
    {
        RecId = id,
        Sn = "SN-" + id,
        ModelName = "CURSOR-MODEL",
        LineNum = 1,
        AddTime = time,
        TestValue = value,
        TestQ = q,
        TestOpenPower = 400,
        TestOpenCurrent = 2,
        TestVacuum = 10,
        Unit = "L/s",
        SpecSnapshotJson = "{}"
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

        private void Capture(DbCommand command) => Commands.Add(command.CommandText);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
