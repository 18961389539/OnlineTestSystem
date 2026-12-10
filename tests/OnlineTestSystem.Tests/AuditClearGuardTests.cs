using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 清空审计前必须确认锚定完好：锚定读不出来还照常删库，
/// 等于用当前链头给一段可能已被篡改的历史背书。
/// </summary>
public class AuditClearGuardTests : IDisposable
{
    private readonly string _dir;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly string _anchorPath;
    private readonly TestDbFactory _factory;

    public AuditClearGuardTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"ots_clear_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "audit.db")}")
            .Options;
        _factory = new TestDbFactory(_options);

        using var db = new AppDbContext(_options);
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _anchorPath = Path.Combine(_dir, "audit.anchor.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private AuditService CreateAudit() => new(_factory, new AuditAnchorStore(_anchorPath));

    private async Task<int> SeedEntriesAsync(AuditService audit)
    {
        for (int i = 0; i < 3; i++)
            await audit.LogAsync("admin", "Administrator", "test.action", "entity", detail: $"row {i}");

        return (await audit.QueryAsync(new AuditQuery())).Count;
    }

    [Fact]
    public async Task ManualClear_IsRefused_WhenAnchorUnreadable()
    {
        var audit = CreateAudit();
        int before = await SeedEntriesAsync(audit);
        Assert.Equal(3, before);

        File.WriteAllText(_anchorPath, "{ this is not the anchor");
        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.ClearAsync());

        // 拒绝之后记录必须原样保留
        Assert.Equal(before, (await audit.QueryAsync(new AuditQuery())).Count);
    }

    [Fact]
    public async Task AutomaticPrune_SkipsQuietly_WhenAnchorUnreadable()
    {
        var audit = CreateAudit();
        await SeedEntriesAsync(audit);

        var failures = new List<Exception>();
        audit.AnchorWriteFailed += failures.Add;

        File.WriteAllText(_anchorPath, "{ broken");

        int deleted = await audit.ClearAsync(
            DateTime.Now.AddDays(1),
            requireIntactAnchor: false);

        Assert.Equal(0, deleted);
        Assert.Single(failures); // 维护任务靠这条告警知道「保留期清理被跳过了」
        Assert.Equal(3, (await audit.QueryAsync(new AuditQuery())).Count);
    }

    [Fact]
    public async Task ManualClear_IsRefused_WhenAnchorHeadMismatch()
    {
        var audit = CreateAudit();
        await SeedEntriesAsync(audit);

        // 锚定指向一个错误哈希：等价于「库被人改过、锚定还是旧的」
        await new AuditAnchorStore(_anchorPath).WriteAsync(
            new AuditAnchor(LastId: 2, LastHash: "NOT_THE_REAL_HASH", Timestamp: DateTime.Now));

        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.ClearAsync());
        Assert.Equal(3, (await audit.QueryAsync(new AuditQuery())).Count);
    }

    [Fact]
    public async Task ManualClear_Succeeds_WhenAnchorIntact()
    {
        var audit = CreateAudit();
        await SeedEntriesAsync(audit);

        // 用库内真实链头写一份匹配的锚定
        await using (var db = new AppDbContext(_options))
        {
            var head = db.AuditEntries.OrderByDescending(x => x.Id).First();
            await new AuditAnchorStore(_anchorPath).WriteAsync(
                new AuditAnchor(head.Id, head.Hash, DateTime.Now));
        }

        int deleted = await audit.ClearAsync();

        Assert.Equal(3, deleted);
        Assert.Empty(await audit.QueryAsync(new AuditQuery()));
    }

    [Fact]
    public async Task ManualClear_WithoutAnchorFile_StillAllowed()
    {
        // 锚定文件不存在（首次装机、或运维把残留文件清掉了）：
        // 没有可保护的对象，不该挡住管理员第一次清理。
        // 注意这与「锚定损坏」是两回事——后者一律拒绝。
        var audit = CreateAudit();
        await SeedEntriesAsync(audit);

        if (File.Exists(_anchorPath)) File.Delete(_anchorPath);
        Assert.False(File.Exists(_anchorPath));

        Assert.Equal(3, await audit.ClearAsync());
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
