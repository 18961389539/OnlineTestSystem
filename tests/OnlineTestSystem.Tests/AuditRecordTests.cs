using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 变更记录（原审计）的查询、清理、CSV 导出与字段级对比回归测试。
/// 单机模式已删除账号/登录/角色权限，这里只保留仍被配方历史等单机功能使用的记录能力。
/// </summary>
public class AuditRecordTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly AuditService _audit;

    public AuditRecordTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_audit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "audit.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _audit = new AuditService(_factory);
    }

    // ── 变更记录查询 ───────────────────────────────────────────────────────

    [Fact]
    public async Task AuditQuery_ToIncludesTheWholeDay()
    {
        var day = new DateTime(2026, 12, 4);
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = day.AddHours(8), UserName = "local", Role = "", Action = AuditActions.ActivateModel
        });
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = day.AddHours(23).AddMinutes(59).AddSeconds(59),
            UserName = "local", Role = "", Action = AuditActions.SaveModel
        });
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = day.AddDays(1), UserName = "local", Role = "", Action = AuditActions.PrintReport
        });

        var list = await _audit.QueryAsync(new AuditQuery(From: day, To: day));

        // 当天 23:59:59 必须在结果里，次日 00:00:00 必须不在
        Assert.Equal(2, list.Count);
        Assert.Equal(AuditActions.SaveModel, list[0].Action);
        Assert.Equal(AuditActions.ActivateModel, list[1].Action);
    }

    [Fact]
    public async Task AuditQuery_FiltersByUserAndAction()
    {
        await _audit.LogAsync("local", "", AuditActions.SaveModel, "M1");
        await _audit.LogAsync("operator", "Operator", AuditActions.PrintReport, "SN1");
        await _audit.LogAsync("operator", "Operator", AuditActions.PrintLabel, "SN2");

        var byUser = await _audit.QueryAsync(new AuditQuery(UserName: "oper"));
        Assert.Equal(2, byUser.Count);

        var byAction = await _audit.QueryAsync(new AuditQuery(Action: AuditActions.PrintLabel));
        var entry = Assert.Single(byAction);
        Assert.Equal("SN2", entry.Target);
    }

    [Fact]
    public async Task AuditClear_RemovesOnlyEntriesBeforeCutoff()
    {
        var day = new DateTime(2026, 12, 4);
        await _audit.AddAsync(new AuditEntry { Timestamp = day, UserName = "a", Action = AuditActions.ResetShiftStatistics });
        await _audit.AddAsync(new AuditEntry { Timestamp = day.AddDays(2), UserName = "b", Action = AuditActions.ResetShiftStatistics });

        int deleted = await _audit.ClearAsync(day.AddDays(1));

        Assert.Equal(1, deleted);
        var left = Assert.Single(await _audit.QueryAsync(new AuditQuery()));
        Assert.Equal("b", left.UserName);
    }

    [Fact]
    public void BuildCsv_EscapesCommaQuoteAndNewline()
    {
        var csv = AuditService.BuildCsv(new[]
        {
            new AuditEntry
            {
                Timestamp = new DateTime(2026, 12, 4, 9, 30, 0),
                UserName = "admin",
                Role = "Administrator",
                Action = AuditActions.SaveModel,
                Target = "C3003, B3",
                BeforeJson = "{\"QHi\":60}",
                AfterJson = "{\"QHi\":65}",
                Detail = "line1\nline2 \"quoted\"",
                Success = true
            }
        });

        Assert.Contains("\"C3003, B3\"", csv);
        Assert.Contains("QHi: 60 → 65", csv);
        Assert.Contains("\"line1\nline2 \"\"quoted\"\"\"", csv);
        Assert.StartsWith("Timestamp,User,Role,Action,Target,Success,ChangedFields,Detail", csv);
    }

    [Fact]
    public void BuildCsv_AcceptsLocalizedLabelsAndFormatters()
    {
        var csv = AuditService.BuildCsv(
            new[]
            {
                new AuditEntry
                {
                    Timestamp = new DateTime(2026, 12, 4, 9, 30, 0),
                    UserName = "admin",
                    Role = "Administrator",
                    Action = AuditActions.SaveModel,
                    Target = "M1",
                    BeforeJson = "{\"QHi\":60}",
                    AfterJson = "{\"QHi\":65}",
                    Detail = "password reset by administrator",
                    Success = true
                }
            },
            new AuditService.AuditCsvLabels(
                "Zeit", "Benutzer", "Rolle", "Aktion", "Ziel", "Erfolg", "Felder", "Detail", "ja", "nein"),
            actionLabel: _ => "Modell gespeichert",
            detailLabel: _ => "Passwort zurückgesetzt",
            fieldLabel: _ => "Obergrenze",
            fieldValue: (_, value) => "Wert " + value);

        Assert.StartsWith("Zeit,Benutzer,Rolle,Aktion,Ziel,Erfolg,Felder,Detail", csv);
        Assert.Contains("Modell gespeichert", csv);
        Assert.Contains("Obergrenze: Wert 60 → Wert 65", csv);
        Assert.Contains("Passwort zurückgesetzt", csv);
        Assert.Contains(",ja,", csv);
    }

    // ── 字段级对比 ─────────────────────────────────────────────────────────

    [Fact]
    public void AuditDiff_Compare_ReturnsOnlyChangedFields()
    {
        var changes = AuditDiff.Compare(
            "{\"QHi\":60,\"VacTime\":10}",
            "{\"QHi\":65,\"VacTime\":10}");

        var change = Assert.Single(changes);
        Assert.Equal("QHi", change.Key);
        Assert.Equal("60", change.Before);
        Assert.Equal("65", change.After);
    }

    [Fact]
    public void AuditDiff_Compare_ReportsAddedAndRemovedFields()
    {
        var changes = AuditDiff.Compare("{\"A\":1}", "{\"B\":2}");

        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, x => x.Key == "A" && x.After == null);
        Assert.Contains(changes, x => x.Key == "B" && x.Before == null);
    }

    [Fact]
    public void AuditDiff_Compare_ToleratesNonJsonSnapshots()
    {
        Assert.Empty(AuditDiff.Compare("legacy plain text", null));
        Assert.Empty(AuditDiff.Compare(null, null));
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
