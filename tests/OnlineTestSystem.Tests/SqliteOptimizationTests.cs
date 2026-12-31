using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// SQLite 专项优化验收：
/// · 查询计划必须命中新复合索引且不出现临时排序 B-tree；
/// · 冗余单列索引被替换，老库重复初始化幂等升级；
/// · WAL 与连接级运行参数（synchronous/cache_size/busy_timeout/wal_autocheckpoint）在所有连接统一生效。
/// </summary>
public class SqliteOptimizationTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly TestDbFactory _factory;

    public SqliteOptimizationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"ots_sqlite_opt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "opt.db");
        _options = SqliteRuntimeConfiguration.Configure(
            new DbContextOptionsBuilder<AppDbContext>(), _dbPath).Options;
        _factory = new TestDbFactory(_options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task Initialize_EnablesWal_AndUnifiedConnectionPragmasAreApplied()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            Assert.Equal("wal", await ScalarStringAsync(db, "PRAGMA journal_mode;"));
            Assert.Equal(2L, await ScalarLongAsync(db, "PRAGMA synchronous;")); // FULL
            Assert.Equal(SqliteRuntimeConfiguration.BusyTimeoutMs, await ScalarLongAsync(db, "PRAGMA busy_timeout;"));
            Assert.Equal(-SqliteRuntimeConfiguration.CacheSizeKb, await ScalarLongAsync(db, "PRAGMA cache_size;"));
            Assert.Equal(SqliteRuntimeConfiguration.WalAutoCheckpointPages,
                await ScalarLongAsync(db, "PRAGMA wal_autocheckpoint;"));
        }

        // 模拟连接池清空后新物理连接：拦截器需重新应用统一参数，WAL 仍为持久化状态。
        SqliteConnection.ClearAllPools();
        await using (var fresh = await _factory.CreateDbContextAsync())
        {
            Assert.Equal(SqliteRuntimeConfiguration.BusyTimeoutMs, await ScalarLongAsync(fresh, "PRAGMA busy_timeout;"));
            Assert.Equal(2L, await ScalarLongAsync(fresh, "PRAGMA synchronous;"));
            Assert.Equal(-SqliteRuntimeConfiguration.CacheSizeKb, await ScalarLongAsync(fresh, "PRAGMA cache_size;"));
            Assert.Equal(SqliteRuntimeConfiguration.WalAutoCheckpointPages,
                await ScalarLongAsync(fresh, "PRAGMA wal_autocheckpoint;"));
            Assert.Equal("wal", await ScalarStringAsync(fresh, "PRAGMA journal_mode;"));
        }
    }

    [Fact]
    public async Task QueryPlans_UseCompositeIndexes_WithoutTempSort_AndRedundantIndexesAreReplaced()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();

        AssertPlanUses(await QueryPlanAsync(conn,
            "SELECT RecId FROM testrecord WHERE ModelName = 'M1' ORDER BY AddTime DESC, RecId DESC LIMIT 200"),
            "IX_testrecord_ModelName_AddTime_RecId", expectTempSort: false);
        AssertPlanUses(await QueryPlanAsync(conn,
            "SELECT RecId FROM testrecord WHERE TestValue = 'NG' ORDER BY AddTime DESC, RecId DESC LIMIT 200"),
            "IX_testrecord_TestValue_AddTime_RecId", expectTempSort: false);
        AssertPlanUses(await QueryPlanAsync(conn,
            "SELECT RecId FROM testrecord WHERE ModelName = 'M1' AND TestValue = 'NG' ORDER BY AddTime DESC, RecId DESC LIMIT 200"),
            "IX_testrecord_ModelName_TestValue_AddTime_RecId", expectTempSort: false);
        AssertPlanUses(await QueryPlanAsync(conn,
            "SELECT RecId FROM testrecord WHERE SpecVersionKey = 'v1' ORDER BY AddTime DESC, RecId DESC LIMIT 200"),
            "IX_testrecord_SpecVersionKey_AddTime_RecId", expectTempSort: false);
        AssertPlanUses(await QueryPlanAsync(conn,
            "SELECT * FROM test_sample WHERE RunRecId = 'R1' ORDER BY ElapsedMs, Sequence"),
            "IX_test_sample_RunRecId_ElapsedMs_Sequence", expectTempSort: false);

        // 统计查询同样应命中新索引覆盖扫描。
        var countPlan = await QueryPlanAsync(conn,
            "SELECT COUNT(*), COALESCE(SUM(CASE WHEN TestValue = 'OK' THEN 1 ELSE 0 END), 0) " +
            "FROM testrecord WHERE ModelName = 'M1' AND TestValue = 'NG'");
        Assert.Contains("IX_testrecord_ModelName_TestValue_AddTime_RecId", string.Join('\n', countPlan),
            StringComparison.OrdinalIgnoreCase);

        var indexes = await IndexNamesAsync(conn);
        Assert.Contains("IX_testrecord_ModelName_AddTime_RecId", indexes);
        Assert.Contains("IX_testrecord_TestValue_AddTime_RecId", indexes);
        Assert.Contains("IX_testrecord_ModelName_TestValue_AddTime_RecId", indexes);
        Assert.Contains("IX_testrecord_SpecVersionKey_AddTime_RecId", indexes);
        Assert.Contains("IX_test_sample_RunRecId_ElapsedMs_Sequence", indexes);
        // 被复合索引前缀覆盖的冗余索引不再存在（降低每台产品写入成本）。
        Assert.DoesNotContain("IX_testrecord_ModelName", indexes);
        Assert.DoesNotContain("IX_testrecord_TestValue", indexes);
        Assert.DoesNotContain("IX_test_sample_RunRecId", indexes);
        Assert.DoesNotContain("IX_test_sample_RunRecId_Step_Sequence", indexes);
    }

    [Fact]
    public async Task OldSchema_WithLegacyIndexes_IsUpgradedIdempotently()
    {
        // 模拟升级前老库索引形态
        await using (var db = await _factory.CreateDbContextAsync())
        {
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_testrecord_ModelName_AddTime_RecId\"");
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_testrecord_TestValue_AddTime_RecId\"");
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_testrecord_ModelName_TestValue_AddTime_RecId\"");
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_testrecord_SpecVersionKey_AddTime_RecId\"");
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_test_sample_RunRecId_ElapsedMs_Sequence\"");
            await db.Database.ExecuteSqlRawAsync(
                "CREATE INDEX IF NOT EXISTS \"IX_testrecord_ModelName\" ON \"testrecord\" (\"ModelName\")");
            await db.Database.ExecuteSqlRawAsync(
                "CREATE INDEX IF NOT EXISTS \"IX_testrecord_TestValue\" ON \"testrecord\" (\"TestValue\")");
            await db.Database.ExecuteSqlRawAsync(
                "CREATE INDEX IF NOT EXISTS \"IX_test_sample_RunRecId\" ON \"test_sample\" (\"RunRecId\")");
            await db.Database.ExecuteSqlRawAsync(
                "CREATE INDEX IF NOT EXISTS \"IX_test_sample_RunRecId_Step_Sequence\" ON \"test_sample\" (\"RunRecId\", \"Step\", \"Sequence\")");
        }

        // 连续初始化两次：老索引被替换为新索引且不报错。
        for (int i = 0; i < 2; i++)
        {
            await using var db = await _factory.CreateDbContextAsync();
            await DatabaseInitializer.InitializeAsync(db);
        }

        await using (var db = await _factory.CreateDbContextAsync())
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var indexes = await IndexNamesAsync(conn);
            Assert.Contains("IX_testrecord_ModelName_AddTime_RecId", indexes);
            Assert.Contains("IX_testrecord_TestValue_AddTime_RecId", indexes);
            Assert.Contains("IX_testrecord_ModelName_TestValue_AddTime_RecId", indexes);
            Assert.Contains("IX_testrecord_SpecVersionKey_AddTime_RecId", indexes);
            Assert.Contains("IX_test_sample_RunRecId_ElapsedMs_Sequence", indexes);
            Assert.DoesNotContain("IX_testrecord_ModelName", indexes);
            Assert.DoesNotContain("IX_testrecord_TestValue", indexes);
            Assert.DoesNotContain("IX_test_sample_RunRecId", indexes);
            Assert.DoesNotContain("IX_test_sample_RunRecId_Step_Sequence", indexes);
        }
    }

    private static void AssertPlanUses(IReadOnlyList<string> plan, string indexName, bool expectTempSort)
    {
        string text = string.Join('\n', plan);
        Assert.Contains(indexName, text, StringComparison.OrdinalIgnoreCase);
        if (!expectTempSort)
            Assert.DoesNotContain("TEMP B-TREE", text, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<List<string>> QueryPlanAsync(DbConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
        var plan = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            plan.Add(reader.GetValue(3)?.ToString() ?? string.Empty);
        return plan;
    }

    private static async Task<List<string>> IndexNamesAsync(DbConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name IN ('testrecord', 'test_sample')";
        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<string> ScalarStringAsync(AppDbContext db, string sql)
    {
        if (db.Database.GetDbConnection().State != ConnectionState.Open)
            await db.Database.OpenConnectionAsync();
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(await cmd.ExecuteScalarAsync()) ?? string.Empty;
    }

    private static async Task<long> ScalarLongAsync(AppDbContext db, string sql)
    {
        if (db.Database.GetDbConnection().State != ConnectionState.Open)
            await db.Database.OpenConnectionAsync();
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
