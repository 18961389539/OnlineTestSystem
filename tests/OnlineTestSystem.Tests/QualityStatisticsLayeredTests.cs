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
/// 质量统计分层加载验收：
/// · 分层结果与旧全量 BuildAsync 结果逐项一致；
/// · 历史补存（最大 AddTime 不变）、更新、删除都会通过业务版本号立即失效缓存；
/// · 概览只做计数聚合，不加载明细列，20k 数据 P95 ≤500ms。
/// </summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class QualityStatisticsLayeredTests : IDisposable
{
    private const string ModelName = "QA-LAYER";
    private readonly string _tempDir;
    private readonly SqlCaptureInterceptor _sql = new();
    private readonly TestDbFactory _factory;
    private readonly QualityStatisticsService _service;

    public QualityStatisticsLayeredTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_layer_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "qa.db")}")
            .AddInterceptors(_sql)
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _service = new QualityStatisticsService(_factory);
    }

    [Fact]
    public async Task LayeredResults_MatchFullBuildSummary_Exactly()
    {
        var day = new DateTime(2026, 12, 4, 8, 0, 0);
        var records = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
        {
            records.Add(Record(
                $"C{i:D3}",
                day.AddMinutes(i),
                ok: i % 8 != 0,
                q: i % 2 == 0 ? 49.5 : 50.5,
                power: i % 10 == 0 ? 900 : 400));
        }
        // previous equal period + last year
        records.Add(Record("P1", day.AddDays(-1).AddHours(1), ok: true, q: 50, power: 400));
        records.Add(Record("P2", day.AddDays(-1).AddHours(1).AddMinutes(1), ok: false, q: 150, power: 400));
        records.Add(Record("Y1", day.AddYears(-1).AddHours(1), ok: true, q: 50, power: 400));
        await SeedAsync(records);

        var query = new QualityQuery(day.Date, day.Date, ModelName);
        var full = await _service.BuildAsync(query);
        var overview = await _service.GetQualityOverviewAsync(query);
        var trend = await _service.GetQualityTrendAsync(query);
        var ng = await _service.GetNgAnalysisAsync(query);
        var capability = await _service.GetCapabilityAsync(query);
        var comparison = await _service.GetComparisonAsync(query);
        var health = await _service.GetDataHealthAsync(query);

        Assert.Equal(full.Total, overview.Total);
        Assert.Equal(full.Ok, overview.Ok);
        Assert.Equal(full.Ng, overview.Ng);
        Assert.Equal(full.YieldPercent, overview.YieldPercent);

        Assert.Equal(full.Buckets.ToList(), trend.Buckets.ToList());
        Assert.Equal(full.TrendDeltaPoints, trend.TrendDeltaPoints);
        Assert.Equal(full.Total, trend.Total);
        Assert.Equal(full.Ok, trend.Ok);

        Assert.Equal(full.NgReasons.ToList(), ng.NgReasons.ToList());
        Assert.Equal(full.NgOccurrences, ng.NgOccurrences);
        Assert.Equal(full.NgWithoutReason, ng.NgWithoutReason);
        Assert.Equal(full.Takt, ng.Takt);

        Assert.Equal(full.Capability.ToList(), capability.ToList());
        Assert.Equal(full.Comparisons, comparison);
        Assert.Equal(full.DataHealth, health);
    }

    [Fact]
    public async Task BusinessVersion_BackfillUpdateDelete_InvalidatesCachedLayers()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        var query = new QualityQuery(time.Date, time.Date, ModelName);
        await SeedAsync(new[] { Record("R1", time, ok: true), Record("R2", time.AddMinutes(1), ok: true) });

        var overview1 = await _service.GetQualityOverviewAsync(query);
        var overviewCached = await _service.GetQualityOverviewAsync(query);
        Assert.Same(overview1, overviewCached);
        Assert.Equal(2, overview1.Total);
        var ng1 = await _service.GetNgAnalysisAsync(query);
        Assert.Empty(ng1.NgReasons);

        long versionBefore = await GetVersionAsync();

        // 历史补存：插入到已有记录更早的时间，最大 AddTime 完全不变，旧实现不会失效。
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.Add(Record("BACKFILL", time.AddHours(-2), ok: false, q: 150));
            await db.SaveChangesAsync();
        }
        Assert.True(await GetVersionAsync() > versionBefore);

        var overview2 = await _service.GetQualityOverviewAsync(query);
        Assert.NotSame(overview1, overview2);
        Assert.Equal(3, overview2.Total);
        Assert.Equal(2, overview2.Ok);
        var ng2 = await _service.GetNgAnalysisAsync(query);
        Assert.NotSame(ng1, ng2);
        Assert.Contains(ng2.NgReasons, x => x.Key == QualityStatisticsKeys.ItemFlow);

        // 修改已有记录字段（AddTime / 数量均不变）也要失效并重算。
        long version2 = await GetVersionAsync();
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var r1 = await db.TestRecords.SingleAsync(x => x.RecId == "R1");
            r1.TestValue = "NG";
            await db.SaveChangesAsync();
        }
        Assert.True(await GetVersionAsync() > version2);
        var overview3 = await _service.GetQualityOverviewAsync(query);
        Assert.NotSame(overview2, overview3);
        Assert.Equal(3, overview3.Total);
        Assert.Equal(1, overview3.Ok);
        Assert.Equal(2, overview3.Ng);

        // 删除已有记录同样通过触发器递增版本并让缓存失效。
        long version3 = await GetVersionAsync();
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var r2 = await db.TestRecords.SingleAsync(x => x.RecId == "R2");
            db.TestRecords.Remove(r2);
            await db.SaveChangesAsync();
        }
        Assert.True(await GetVersionAsync() > version3);
        var overview4 = await _service.GetQualityOverviewAsync(query);
        Assert.NotSame(overview3, overview4);
        Assert.Equal(2, overview4.Total);
        Assert.Equal(0, overview4.Ok);
        Assert.Equal(2, overview4.Ng);
    }

    [Fact]
    public async Task Overview_OnlyRunsCountAggregate_AndMeetsP95TargetOn20kRows()
    {
        const int total = 20_000;
        var start = new DateTime(2026, 12, 4, 0, 0, 0);
        await SeedRawAsync(total, start);
        var query = new QualityQuery(start.Date, start.Date);

        _sql.Clear();
        var overview = await _service.GetQualityOverviewAsync(query);
        Assert.Equal(total, overview.Total);
        Assert.Contains(_sql.Commands, sql => sql.Contains("COUNT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_sql.Commands, sql =>
            sql.Contains("SpecSnapshotJson", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("TestOpenPower", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("SamplePointsJson", StringComparison.OrdinalIgnoreCase));

        // 每次用新服务实例测冷缓存概览查询。
        var times = new List<double>();
        for (int i = 0; i < 12; i++)
        {
            var service = new QualityStatisticsService(_factory);
            var sw = Stopwatch.StartNew();
            var result = await service.GetQualityOverviewAsync(query);
            sw.Stop();
            Assert.Equal(total, result.Total);
            if (i >= 2) times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        double p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        Console.WriteLine($"BENCH quality overview 20k p95={p95:F1}ms");
        Assert.True(p95 <= 500, $"overview p95={p95:F1}ms > 500ms");
    }

    private async Task<long> GetVersionAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await DatabaseInitializer.GetBusinessVersionAsync(db);
    }

    private async Task SeedAsync(IEnumerable<TestRecord> records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private async Task SeedRawAsync(int count, DateTime start)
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
        "RecId" => "printf('Q%08d', x)",
        "Sn" => "printf('SNQ%08d', x)",
        "ModelName" => "'QA-LAYER'",
        "TestValue" => "CASE WHEN x % 10 = 0 THEN 'NG' ELSE 'OK' END",
        "AddTime" => $"strftime('%Y-%m-%d %H:%M:%S', '{start:yyyy-MM-dd HH:mm:ss}', '+' || (x % 72000) || ' seconds')",
        "Unit" => "'L/s'",
        "Standard" => "'CN'",
        "SpecSnapshotJson" => "'{}'",
        "SamplePointsJson" => "''",
        "LineNum" => "1",
        _ => type.ToUpperInvariant() switch
        {
            "INTEGER" => "0",
            "REAL" => "0.0",
            _ => notNull ? "''" : "NULL"
        }
    };

    private static string SnapshotJson() => SpecSnapshot.From(
        new VacuumModelSetting
        {
            ModelName = ModelName,
            QLo = 40,
            QHi = 60,
            OpenPowerLo = 0,
            OpenPowerHi = 800,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            EnableOpenTest = true,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = true
        },
        new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

    private static TestRecord Record(
        string recId,
        DateTime time,
        bool ok,
        double q = 50,
        double power = 400) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = ModelName,
        LineNum = 1,
        AddTime = time,
        Unit = "L/s",
        TestQ = q,
        TestOpenPower = power,
        TestOpenCurrent = 2,
        TestVacuum = 10,
        ExportP = 0,
        ExportEta = "0",
        Standard = "CN",
        TestValue = ok ? "OK" : "NG",
        SpecSnapshotJson = SnapshotJson()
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
