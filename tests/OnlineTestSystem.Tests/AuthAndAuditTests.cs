using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 账号登录、角色权限与审计流水的回归测试。
/// 每个测试用独立的临时 SQLite 库，走与现场一致的 DatabaseInitializer（含账号播种）。
/// </summary>
public class AuthAndAuditTests : IDisposable
{
    private const string DefaultPassword = "123456";
    private const string StrongPassword = "Line#2026ok";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly AuditService _audit;
    private readonly UserAccountService _accounts;

    public AuthAndAuditTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_auth_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "auth.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _audit = new AuditService(_factory);
        _accounts = new UserAccountService(_factory, _audit);
    }

    // ── 播种 ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Seed_CreatesThreeAccountsWithDefaultPassword()
    {
        var users = await _accounts.ListUsersAsync();

        Assert.Equal(3, users.Count);
        Assert.Contains(users, x => x.UserName == "admin" && x.Role == UserRole.Administrator);
        Assert.Contains(users, x => x.UserName == "inspector" && x.Role == UserRole.Inspector);
        Assert.Contains(users, x => x.UserName == "operator" && x.Role == UserRole.Operator);

        // 播种口令都是默认口令，必须强制首次改密
        Assert.All(users, x => Assert.True(x.MustChangePassword));
        Assert.All(users, x => Assert.StartsWith("PBKDF2$", x.PasswordHash));
    }

    [Fact]
    public async Task Initialize_WithForcePasswordChangeDisabled_ClearsExistingFlags()
    {
        await using var db = await _factory.CreateDbContextAsync();
        await DatabaseInitializer.InitializeAsync(db, enforcePasswordChange: false);

        var users = await _accounts.ListUsersAsync();
        Assert.Equal(3, users.Count);
        Assert.All(users, x => Assert.False(x.MustChangePassword));
    }

    [Fact]
    public async Task CreateAndReset_WithForcePasswordChangeDisabled_DoNotSetFlag()
    {
        var accounts = new UserAccountService(_factory, _audit, enforcePasswordChange: false);

        var created = await accounts.CreateUserAsync(
            "admin", "noforce", "No Force", UserRole.Operator, StrongPassword, "Administrator");
        Assert.True(created.Ok);

        var user = (await accounts.ListUsersAsync()).Single(x => x.UserName == "noforce");
        Assert.False(user.MustChangePassword);

        var reset = await accounts.ResetPasswordAsync("admin", user.Id, "Line#2026ok2", "Administrator");
        Assert.True(reset.Ok);

        var after = await accounts.GetByIdAsync(user.Id);
        Assert.False(after!.MustChangePassword);
    }

    // ── 登录 ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Login_WithCorrectPassword_SucceedsAndWritesAudit()
    {
        var result = await _accounts.LoginAsync("admin", DefaultPassword);

        Assert.True(result.Success);
        Assert.NotNull(result.User);
        Assert.Equal(UserRole.Administrator, result.User!.Role);
        Assert.NotNull(result.User.LastLoginAt);

        var entries = await _audit.QueryAsync(new AuditQuery(Action: AuditActions.Login));
        var entry = Assert.Single(entries);
        Assert.Equal("admin", entry.UserName);
        Assert.True(entry.Success);

        // 口令哈希绝不能进审计
        Assert.DoesNotContain("PasswordHash", entry.AfterJson ?? string.Empty);
        Assert.DoesNotContain("PBKDF2", entry.AfterJson ?? string.Empty);
    }

    [Fact]
    public async Task Login_UnknownUser_FailsAndIsAudited()
    {
        var result = await _accounts.LoginAsync("ghost", DefaultPassword);

        Assert.False(result.Success);
        Assert.Equal("AuthErrUnknownUser", result.ErrorKey);

        var entries = await _audit.QueryAsync(new AuditQuery(Action: AuditActions.LoginFailed));
        var entry = Assert.Single(entries);
        Assert.False(entry.Success);
        Assert.Equal("ghost", entry.UserName);
    }

    [Fact]
    public async Task Login_WrongPassword_CountsDownRemainingAttempts()
    {
        var first = await _accounts.LoginAsync("operator", "wrong-one");
        Assert.Equal("AuthErrBadPassword", first.ErrorKey);
        Assert.Equal(UserAccountService.MaxFailedAttempts - 1, first.AttemptsLeft);

        var second = await _accounts.LoginAsync("operator", "wrong-two");
        Assert.Equal(UserAccountService.MaxFailedAttempts - 2, second.AttemptsLeft);

        var user = await _accounts.GetByIdAsync((await _accounts.ListUsersAsync())
            .Single(x => x.UserName == "operator").Id);
        Assert.Equal(2, user!.FailedAttempts);
    }

    [Fact]
    public async Task Login_FifthFailure_LocksAccountEvenWithCorrectPassword()
    {
        for (int i = 0; i < UserAccountService.MaxFailedAttempts - 1; i++)
            Assert.Equal("AuthErrBadPassword", (await _accounts.LoginAsync("operator", "nope" + i)).ErrorKey);

        var locked = await _accounts.LoginAsync("operator", "nope-last");
        Assert.Equal("AuthErrLocked", locked.ErrorKey);
        Assert.True(locked.RemainingSeconds > 0);

        // 锁定按账号落库：正确口令也进不去
        var afterLock = await _accounts.LoginAsync("operator", DefaultPassword);
        Assert.False(afterLock.Success);
        Assert.Equal("AuthErrLocked", afterLock.ErrorKey);
    }

    [Fact]
    public async Task Login_AfterLockExpires_SucceedsAndClearsLock()
    {
        for (int i = 0; i < UserAccountService.MaxFailedAttempts; i++)
            await _accounts.LoginAsync("operator", "nope" + i);

        await using (var db = await _factory.CreateDbContextAsync())
        {
            var user = await db.Users.SingleAsync(x => x.UserName == "operator");
            user.LockedUntil = DateTime.Now.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var result = await _accounts.LoginAsync("operator", DefaultPassword);
        Assert.True(result.Success);

        var reloaded = await _accounts.GetByIdAsync(result.User!.Id);
        Assert.Null(reloaded!.LockedUntil);
        Assert.Equal(0, reloaded.FailedAttempts);
    }

    [Fact]
    public async Task Login_DisabledAccount_IsRejected()
    {
        var operatorId = (await _accounts.ListUsersAsync()).Single(x => x.UserName == "operator").Id;
        var (ok, _) = await _accounts.UpdateUserAsync("admin", operatorId, "Line Operator", UserRole.Operator, isActive: false);
        Assert.True(ok);

        var result = await _accounts.LoginAsync("operator", DefaultPassword);
        Assert.False(result.Success);
        Assert.Equal("AuthErrInactive", result.ErrorKey);
    }

    // ── 账号管理 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateUser_RejectsWeakPasswordAndDuplicateName()
    {
        var weak = await _accounts.CreateUserAsync("admin", "bob", "Bob", UserRole.Operator, "123456");
        Assert.False(weak.Ok);
        Assert.Equal("AuthErrPwdWeak", weak.ErrorKey);

        var shortPwd = await _accounts.CreateUserAsync("admin", "bob", "Bob", UserRole.Operator, "123");
        Assert.False(shortPwd.Ok);
        Assert.Equal("AuthErrPwdShort", shortPwd.ErrorKey);

        var created = await _accounts.CreateUserAsync("admin", "bob", "Bob", UserRole.Operator, StrongPassword);
        Assert.True(created.Ok);

        var duplicate = await _accounts.CreateUserAsync("admin", "bob", "Bob 2", UserRole.Inspector, StrongPassword);
        Assert.False(duplicate.Ok);
        Assert.Equal("AuthErrUserExists", duplicate.ErrorKey);
    }

    [Fact]
    public async Task CreateUser_AuditSnapshotNeverContainsPasswordHash()
    {
        await _accounts.CreateUserAsync("admin", "bob", "Bob", UserRole.Inspector, StrongPassword);

        var entries = await _audit.QueryAsync(new AuditQuery(Action: AuditActions.CreateUser));
        var entry = Assert.Single(entries);

        Assert.Equal("bob", entry.Target);
        Assert.DoesNotContain("PasswordHash", entry.AfterJson ?? string.Empty);
        Assert.DoesNotContain(StrongPassword, entry.AfterJson ?? string.Empty);
        Assert.Contains("Inspector", entry.AfterJson ?? string.Empty);
    }

    [Fact]
    public async Task UpdateUser_CannotDemoteOrDisableLastAdministrator()
    {
        var adminId = (await _accounts.ListUsersAsync()).Single(x => x.UserName == "admin").Id;

        var demote = await _accounts.UpdateUserAsync("admin", adminId, "Administrator", UserRole.Operator, isActive: true);
        Assert.False(demote.Ok);
        Assert.Equal("AuthErrLastAdmin", demote.ErrorKey);

        var disable = await _accounts.UpdateUserAsync("admin", adminId, "Administrator", UserRole.Administrator, isActive: false);
        Assert.False(disable.Ok);
        Assert.Equal("AuthErrLastAdmin", disable.ErrorKey);

        var reloaded = await _accounts.GetByIdAsync(adminId);
        Assert.Equal(UserRole.Administrator, reloaded!.Role);
        Assert.True(reloaded.IsActive);
    }

    [Fact]
    public async Task DeleteUser_CannotRemoveLastAdministrator()
    {
        var adminId = (await _accounts.ListUsersAsync()).Single(x => x.UserName == "admin").Id;

        var result = await _accounts.DeleteUserAsync("admin", adminId);

        Assert.False(result.Ok);
        Assert.Equal("AuthErrLastAdmin", result.ErrorKey);
        Assert.Equal(3, (await _accounts.ListUsersAsync()).Count);
    }

    [Fact]
    public async Task DeleteUser_RemovesNonAdminAndAuditsBeforeSnapshot()
    {
        var operatorId = (await _accounts.ListUsersAsync()).Single(x => x.UserName == "operator").Id;

        var result = await _accounts.DeleteUserAsync("admin", operatorId);

        Assert.True(result.Ok);
        Assert.DoesNotContain(await _accounts.ListUsersAsync(), x => x.UserName == "operator");

        var entry = Assert.Single(await _audit.QueryAsync(new AuditQuery(Action: AuditActions.DeleteUser)));
        Assert.Contains("operator", entry.BeforeJson ?? string.Empty);
        Assert.DoesNotContain("PasswordHash", entry.BeforeJson ?? string.Empty);
    }

    [Fact]
    public async Task ResetPassword_ForcesChangeAtNextLoginAndKeepsPasswordOutOfAudit()
    {
        var operatorId = (await _accounts.ListUsersAsync()).Single(x => x.UserName == "operator").Id;

        var result = await _accounts.ResetPasswordAsync("admin", operatorId, StrongPassword);
        Assert.True(result.Ok);

        var user = await _accounts.GetByIdAsync(operatorId);
        Assert.True(user!.MustChangePassword);

        var entry = Assert.Single(await _audit.QueryAsync(new AuditQuery(Action: AuditActions.ResetUserPassword)));
        Assert.Null(entry.BeforeJson);
        Assert.Null(entry.AfterJson);
        Assert.DoesNotContain(StrongPassword, entry.Detail ?? string.Empty);
    }

    [Fact]
    public async Task ChangeOwnPassword_ValidatesOldSameAndWeak()
    {
        var operatorId = (await _accounts.ListUsersAsync()).Single(x => x.UserName == "operator").Id;

        var wrongOld = await _accounts.ChangeOwnPasswordAsync(operatorId, "not-the-password", StrongPassword);
        Assert.False(wrongOld.Ok);
        Assert.Equal("AuthErrOldPassword", wrongOld.ErrorKey);

        var weak = await _accounts.ChangeOwnPasswordAsync(operatorId, DefaultPassword, "password");
        Assert.False(weak.Ok);
        Assert.Equal("AuthErrPwdWeak", weak.ErrorKey);

        var ok = await _accounts.ChangeOwnPasswordAsync(operatorId, DefaultPassword, StrongPassword);
        Assert.True(ok.Ok);

        // 改完之后再改成同一个口令：策略检查已通过，落到「新旧相同」这条上
        var same = await _accounts.ChangeOwnPasswordAsync(operatorId, StrongPassword, StrongPassword);
        Assert.False(same.Ok);
        Assert.Equal("AuthErrPwdSame", same.ErrorKey);

        var user = await _accounts.GetByIdAsync(operatorId);
        Assert.False(user!.MustChangePassword);
        Assert.True((await _accounts.LoginAsync("operator", StrongPassword)).Success);
    }

    [Theory]
    [InlineData("bob", "12345", "AuthErrPwdShort")]
    [InlineData("operator1", "operator1", "AuthErrPwdWeak")]
    [InlineData("bob", "admin123", "AuthErrPwdWeak")]
    public void PasswordPolicy_RejectsShortWeakAndSameAsUserName(string userName, string password, string expected)
    {
        Assert.False(UserAccountService.IsPasswordAcceptable(userName, password, out string error));
        Assert.Equal(expected, error);
    }

    [Fact]
    public void PasswordPolicy_AcceptsReasonablePassword()
    {
        Assert.True(UserAccountService.IsPasswordAcceptable("bob", StrongPassword, out string error));
        Assert.Equal(string.Empty, error);
    }

    // ── 审计查询 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AuditQuery_ToIncludesTheWholeDay()
    {
        var day = new DateTime(2026, 12, 4);
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = day.AddHours(8), UserName = "admin", Role = "Administrator", Action = AuditActions.Login
        });
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = day.AddHours(23).AddMinutes(59).AddSeconds(59),
            UserName = "admin", Role = "Administrator", Action = AuditActions.SaveModel
        });
        await _audit.AddAsync(new AuditEntry
        {
            Timestamp = day.AddDays(1), UserName = "admin", Role = "Administrator", Action = AuditActions.PrintReport
        });

        var list = await _audit.QueryAsync(new AuditQuery(From: day, To: day));

        // 当天 23:59:59 必须在结果里，次日 00:00:00 必须不在
        Assert.Equal(2, list.Count);
        Assert.Equal(AuditActions.SaveModel, list[0].Action);
        Assert.Equal(AuditActions.Login, list[1].Action);
    }

    [Fact]
    public async Task AuditQuery_FiltersByUserAndAction()
    {
        await _audit.LogAsync("admin", "Administrator", AuditActions.SaveModel, "M1");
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
        await _audit.AddAsync(new AuditEntry { Timestamp = day, UserName = "a", Action = AuditActions.Login });
        await _audit.AddAsync(new AuditEntry { Timestamp = day.AddDays(2), UserName = "b", Action = AuditActions.Login });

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
            "{\"Role\":\"Operator\",\"IsActive\":true}",
            "{\"Role\":\"Inspector\",\"IsActive\":true}");

        var change = Assert.Single(changes);
        Assert.Equal("Role", change.Key);
        Assert.Equal("Operator", change.Before);
        Assert.Equal("Inspector", change.After);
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

    // ── 角色权限 ───────────────────────────────────────────────────────────

    [Fact]
    public void RolePermissions_OperatorCanRunAndViewButNotAdminister()
    {
        Assert.True(RolePermissions.Has(UserRole.Operator, AppPermission.RunTest));
        Assert.True(RolePermissions.Has(UserRole.Operator, AppPermission.ViewHistory));
        Assert.True(RolePermissions.Has(UserRole.Operator, AppPermission.ViewQuality));

        Assert.False(RolePermissions.Has(UserRole.Operator, AppPermission.ViewAudit));
        Assert.False(RolePermissions.Has(UserRole.Operator, AppPermission.EditCalibration));
        Assert.False(RolePermissions.Has(UserRole.Operator, AppPermission.EditSystemSettings));
        Assert.False(RolePermissions.Has(UserRole.Operator, AppPermission.ManageUsers));
    }

    [Fact]
    public void RolePermissions_InspectorAddsCalibrationMaintenanceAndAudit()
    {
        Assert.True(RolePermissions.Has(UserRole.Inspector, AppPermission.EditCalibration));
        Assert.True(RolePermissions.Has(UserRole.Inspector, AppPermission.Maintenance));
        Assert.True(RolePermissions.Has(UserRole.Inspector, AppPermission.ResetStatistics));
        Assert.True(RolePermissions.Has(UserRole.Inspector, AppPermission.ViewAudit));

        Assert.False(RolePermissions.Has(UserRole.Inspector, AppPermission.EditModels));
        Assert.False(RolePermissions.Has(UserRole.Inspector, AppPermission.ManageUsers));
    }

    [Fact]
    public void RolePermissions_AdministratorHasEveryDefinedPermission()
    {
        var all = Enum.GetValues<AppPermission>()
            .Where(x => x != AppPermission.None)
            .Aggregate(AppPermission.None, (acc, x) => acc | x);

        Assert.Equal(all, RolePermissions.For(UserRole.Administrator));
        Assert.True(RolePermissions.Has(UserRole.Administrator, all));
        Assert.True(RolePermissions.Has(UserRole.Administrator, AppPermission.None));
    }

    [Fact]
    public void RolePermissions_HasAnyMatchesPartialOverlap()
    {
        Assert.True(RolePermissions.HasAny(UserRole.Operator,
            AppPermission.EditModels | AppPermission.RunTest));
        Assert.False(RolePermissions.HasAny(UserRole.Operator,
            AppPermission.EditModels | AppPermission.ManageUsers));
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
