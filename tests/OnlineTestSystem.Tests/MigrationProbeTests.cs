using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 迁移探针守卫。
///
/// <see cref="DatabaseInitializer"/> 靠 <c>MigrationProbes</c> 的指纹判断「旧库已经到哪一步」，
/// 顺序与迁移顺序强绑定：漏补一条，旧库升级会在那个迁移处静默 break，
/// 表现为「升级后功能缺列但没有任何报错」。这里用测试把这条约束固定住。
/// </summary>
public class MigrationProbeTests : IDisposable
{
    private readonly string _dir;
    private readonly DbContextOptions<AppDbContext> _options;

    public MigrationProbeTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"ots_mig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "probe.db")}")
            .Options;
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void EveryMigration_HasAProbe()
    {
        using var db = new AppDbContext(_options);
        var migrations = db.Database.GetMigrations().ToList();
        var suffixes = DatabaseInitializer.ProbeSuffixes.ToList();

        var missing = migrations
            .Where(m => !suffixes.Any(s => m.Contains(s, StringComparison.Ordinal)))
            .ToList();

        Assert.True(
            missing.Count == 0,
            "以下迁移没有对应探针，旧库升级会在它们处静默中断：\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Probes_AreDeclaredInMigrationOrder()
    {
        using var db = new AppDbContext(_options);
        var migrations = db.Database.GetMigrations().ToList();
        var suffixes = DatabaseInitializer.ProbeSuffixes.ToList();

        // 每个迁移匹配到的探针下标；必须随迁移顺序单调递增，
        // 否则指纹会在错误的迁移处命中，把后面的表当成「已经建过」。
        var indexes = new List<int>();
        foreach (var migration in migrations)
        {
            int index = suffixes.FindIndex(s => migration.Contains(s, StringComparison.Ordinal));
            indexes.Add(index);
        }

        Assert.DoesNotContain(-1, indexes);
        Assert.Equal(indexes.OrderBy(x => x).ToList(), indexes);
    }

    [Fact]
    public void ProbeSuffixes_HaveNoDuplicates()
    {
        var suffixes = DatabaseInitializer.ProbeSuffixes.ToList();

        Assert.Equal(suffixes.Count, suffixes.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// EnsureCreated 建库路径要能把「已存在哪些表/列」翻译成 __EFMigrationsHistory 记录，
    /// 否则后续 Migrate() 会重复建表。这里跑一次初始化，断言记录数与迁移数一致。
    /// </summary>
    [Fact]
    public async Task Initialize_RecordsEveryMigrationForFreshDatabase()
    {
        using (var db = new AppDbContext(_options))
        {
            await DatabaseInitializer.InitializeAsync(db);
        }

        using var check = new AppDbContext(_options);
        int recorded = await check.Database
            .GetAppliedMigrationsAsync()
            .ContinueWith(t => t.Result.Count());

        Assert.Equal(check.Database.GetMigrations().Count(), recorded);
    }
}
