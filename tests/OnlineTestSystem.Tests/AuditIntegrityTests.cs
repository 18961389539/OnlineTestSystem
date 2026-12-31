using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 审计哈希链与外部锚定：正常链可验证；改内容、删中间、删链头都会被发现；
/// 保留策略清理旧记录后仍能继续校验。
/// </summary>
public class AuditIntegrityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly AuditAnchorStore _anchorStore;
    private readonly AuditService _audit;
    private readonly AuditIntegrityService _integrity;

    public AuditIntegrityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_audit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "audit.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using (var db = _factory.CreateDbContext())
        {
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        }

        _anchorStore = new AuditAnchorStore(Path.Combine(_tempDir, "anchor", "audit-anchor.json"));
        _audit = new AuditService(_factory, _anchorStore);
        _integrity = new AuditIntegrityService(_factory, _anchorStore);
    }

    [Fact]
    public async Task Chain_VerifiesCleanEntriesWithAnchor()
    {
        await LogThreeAsync();

        var result = await _integrity.VerifyAsync();

        Assert.True(result.Success, result.Failure);
        Assert.True(result.Anchored);
        Assert.Equal(3, result.Checked);
        Assert.Equal(0, result.Unanchored);

        await using var db = _factory.CreateDbContext();
        var entries = await db.AuditEntries.OrderBy(x => x.Id).ToListAsync();
        Assert.All(entries, x => Assert.True(AuditHash.IsValid(x)));
        Assert.Equal(string.Empty, entries[0].PrevHash);
        Assert.Equal(entries[0].Hash, entries[1].PrevHash);
        Assert.Equal(entries[1].Hash, entries[2].PrevHash);
    }

    [Fact]
    public async Task Chain_ConcurrentWritesRemainLinearAndAnchored()
    {
        await Task.WhenAll(Enumerable.Range(0, 24).Select(index =>
            _audit.LogAsync(
                "admin",
                "Administrator",
                AuditActions.Login,
                $"session-{index:D2}")));

        var result = await _integrity.VerifyAsync();

        Assert.True(result.Success, result.Failure);
        Assert.True(result.Anchored);
        Assert.Equal(24, result.Checked);
        Assert.Equal(0, result.Unanchored);
        await using var db = _factory.CreateDbContext();
        Assert.Equal(24, await db.AuditEntries.CountAsync());
    }

    [Fact]
    public async Task Chain_DetectsModifiedRecord()
    {
        await LogThreeAsync();

        int targetId;
        await using (var db = _factory.CreateDbContext())
        {
            targetId = await db.AuditEntries.OrderBy(x => x.Id).Select(x => x.Id).Skip(1).FirstAsync();
            await db.AuditEntries.Where(x => x.Id == targetId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Detail, "tampered"));
        }

        var result = await _integrity.VerifyAsync();

        Assert.False(result.Success);
        Assert.Equal("content-hash", result.Failure);
        Assert.Equal(targetId, result.BrokenId);
    }

    [Fact]
    public async Task Chain_DetectsDeletedMiddleRecord()
    {
        await LogThreeAsync();

        int secondId;
        int thirdId;
        await using (var db = _factory.CreateDbContext())
        {
            var ids = await db.AuditEntries.OrderBy(x => x.Id).Select(x => x.Id).ToListAsync();
            secondId = ids[1];
            thirdId = ids[2];
            await db.AuditEntries.Where(x => x.Id == secondId).ExecuteDeleteAsync();
        }

        var result = await _integrity.VerifyAsync();

        Assert.False(result.Success);
        Assert.Equal("chain-link", result.Failure);
        Assert.Equal(thirdId, result.BrokenId);
    }

    [Fact]
    public async Task Anchor_DetectsDeletedHeadRecord()
    {
        await LogThreeAsync();

        await using (var db = _factory.CreateDbContext())
        {
            int lastId = await db.AuditEntries.OrderByDescending(x => x.Id).Select(x => x.Id).FirstAsync();
            await db.AuditEntries.Where(x => x.Id == lastId).ExecuteDeleteAsync();
        }

        var result = await _integrity.VerifyAsync();

        Assert.False(result.Success);
        Assert.Equal("anchor-head-missing", result.Failure);
    }

    [Fact]
    public async Task Anchor_IsNotAdvancedAfterHeadDeletion()
    {
        await LogThreeAsync();

        await using (var db = _factory.CreateDbContext())
        {
            int lastId = await db.AuditEntries.OrderByDescending(x => x.Id).Select(x => x.Id).FirstAsync();
            await db.AuditEntries.Where(x => x.Id == lastId).ExecuteDeleteAsync();
        }

        // 删除链头后再写一条审计，不能把锚定悄悄推进到当前库的最后一条。
        await _audit.LogAsync("admin", "Administrator", AuditActions.Login, "session", detail: "after deletion");

        var result = await _integrity.VerifyAsync();

        Assert.False(result.Success);
        Assert.Equal("anchor-head-missing", result.Failure);
    }

    /// <summary>
    /// 锚定文件存在但读不出来（损坏、半截写入、权限）时，**绝不能**拿当前库的链头
    /// 重写一份新锚定 —— 那等于用「现在的数据库」给可能被改过的历史背书，把
    /// 「锚定被破坏」洗成「从未锚定」。只能停止推进并如实上报。
    /// </summary>
    [Fact]
    public async Task CorruptAnchor_IsFrozenInsteadOfRewritten()
    {
        await LogThreeAsync();

        string corrupt = "{ \"LastId\": 3, ";  // 典型的半截写入
        File.WriteAllText(_anchorStore.Path, corrupt);

        var failures = new List<Exception>();
        void OnFailed(Exception ex) => failures.Add(ex);
        _audit.AnchorWriteFailed += OnFailed;
        try
        {
            await _audit.LogAsync("admin", "Administrator", AuditActions.Login, "session",
                detail: "after corrupt anchor");
        }
        finally
        {
            _audit.AnchorWriteFailed -= OnFailed;
        }

        Assert.Equal(corrupt, File.ReadAllText(_anchorStore.Path));
        Assert.Single(failures);
        Assert.Contains("unreadable", failures[0].Message, StringComparison.OrdinalIgnoreCase);

        // 校验端要报「锚定不可读」，而不是含糊的「未锚定」。
        var result = await _integrity.VerifyAsync();
        Assert.False(result.Success);
        Assert.Equal("anchor-unreadable", result.Failure);
    }

    /// <summary>启动补链（旧审计没哈希）时，锚定损坏同样不能重建初始链头。</summary>
    [Fact]
    public async Task CorruptAnchor_IsNotRebuiltByChainBackfill()
    {
        await using (var db = _factory.CreateDbContext())
        {
            db.AuditEntries.Add(new AuditEntry
            {
                Timestamp = DateTime.Now,
                UserName = "legacy",
                Role = "Administrator",
                Action = AuditActions.Login,
                Target = "old",
                Hash = string.Empty,
                PrevHash = string.Empty
            });
            await db.SaveChangesAsync();
        }

        string corrupt = "not json at all";
        Directory.CreateDirectory(Path.GetDirectoryName(_anchorStore.Path)!);
        File.WriteAllText(_anchorStore.Path, corrupt);

        var failures = new List<Exception>();
        void OnFailed(Exception ex) => failures.Add(ex);
        _audit.AnchorWriteFailed += OnFailed;
        try
        {
            await _audit.EnsureChainAsync();
        }
        finally
        {
            _audit.AnchorWriteFailed -= OnFailed;
        }

        Assert.Equal(corrupt, File.ReadAllText(_anchorStore.Path));
        Assert.Single(failures);
    }

    [Fact]
    public async Task ClearAll_ThenNewEntryStillVerifies()
    {
        await LogThreeAsync();

        await _audit.ClearAsync();
        await _audit.LogAsync("admin", "Administrator", AuditActions.Login, "session", detail: "new chain");

        var result = await _integrity.VerifyAsync();

        Assert.True(result.Success, result.Failure);
        Assert.True(result.Anchored);
    }

    [Fact]
    public async Task Retention_PrunesOldEntriesAndKeepsChainVerifiable()
    {
        var old = DateTime.Now.AddDays(-400);
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = old,
            UserName = "admin",
            Role = "Administrator",
            Action = AuditActions.Login,
            Target = "old"
        });
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = "admin",
            Role = "Administrator",
            Action = AuditActions.SaveModel,
            Target = "recent"
        });

        int deleted = await _audit.PruneAsync(365);

        Assert.Equal(1, deleted);
        var result = await _integrity.VerifyAsync();
        Assert.True(result.Success, result.Failure);
        Assert.True(result.Anchored);

        await using var db = _factory.CreateDbContext();
        Assert.Equal(2, await db.AuditEntries.CountAsync()); // recent + retention entry
        Assert.Contains(await db.AuditEntries.ToListAsync(), x => x.Action == AuditActions.AuditRetention);
    }

    [Fact]
    public async Task ModelSave_AuditFailureRollsBackBusinessChange()
    {
        var repo = new OnlineTestRepository(_factory);
        var model = await repo.GetModelByNameAsync("C3003-B3");
        Assert.NotNull(model);
        double originalQHi = model!.QHi;
        model.QHi = originalQHi + 100;

        var settings = await repo.GetRuntimeSettingsAsync();
        int originalRetention = settings.AuditRetentionDays;
        settings.AuditRetentionDays = 30;

        // 必填 UserName 置空，让审计插入在数据库约束处失败。
        var invalidAudit = new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = null!,
            Role = "Administrator",
            Action = AuditActions.SaveModel,
            Target = model.ModelName
        };

        await Assert.ThrowsAnyAsync<Exception>(() =>
            repo.SaveModelConfigurationAsync(model, audits: new[] { invalidAudit }));

        var reloadedModel = await repo.GetModelByNameAsync("C3003-B3");
        var reloadedSettings = await repo.GetRuntimeSettingsAsync();
        Assert.Equal(originalQHi, reloadedModel!.QHi);
        Assert.Equal(originalRetention, reloadedSettings.AuditRetentionDays);

        await using var db = _factory.CreateDbContext();
        Assert.Empty(await db.AuditEntries.ToListAsync());
    }

    [Fact]
    public async Task SaveChanges_AuditFailureRollsBackBusinessChange()
    {
        int originalRetention;
        await using (var db = _factory.CreateDbContext())
        {
            var settings = await db.RuntimeSettings.SingleAsync();
            originalRetention = settings.AuditRetentionDays;
            settings.AuditRetentionDays = originalRetention + 7;

            var invalidAudit = new AuditEntry
            {
                Timestamp = DateTime.Now,
                UserName = null!,
                Role = "",
                Action = AuditActions.SaveRuntimeSettings,
                Target = "runtime_settings"
            };
            await AuditChain.AttachAsync(db, invalidAudit);

            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
        }

        await using var verifyDb = _factory.CreateDbContext();
        var unchanged = await verifyDb.RuntimeSettings.SingleAsync();
        Assert.Equal(originalRetention, unchanged.AuditRetentionDays);
    }

    private async Task LogThreeAsync()
    {
        await _audit.LogAsync("admin", "Administrator", AuditActions.Login, "session", detail: "one");
        await _audit.LogAsync("admin", "Administrator", AuditActions.SaveModel, "MODEL", detail: "two");
        await _audit.LogAsync("admin", "Administrator", AuditActions.SaveCalibration, "Amend3a", detail: "three");
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
