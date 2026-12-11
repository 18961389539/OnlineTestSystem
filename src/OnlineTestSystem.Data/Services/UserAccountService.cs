using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>登录结果。ErrorKey 是资源键，由界面本地化；成功时 User 非空。</summary>
public sealed record LoginResult(
    bool Success,
    AppUser? User,
    string ErrorKey = "",
    int RemainingSeconds = 0,
    int AttemptsLeft = 0);

/// <summary>
/// 账号与角色：登录（含失败锁定）、账号增改、口令修改与重置。
/// 失败锁定按账号落库（不是进程内静态），重启程序也绕不过去。
/// </summary>
public sealed class UserAccountService
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(5);
    public const int MinPasswordLength = 6;

    private static readonly string[] WeakPasswords =
    {
        "123456", "1234567", "12345678", "password", "admin", "admin123", "abc123", "111111"
    };

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly AuditService _audit;
    private readonly bool _enforcePasswordChange;

    /// <summary>
    /// <paramref name="enforcePasswordChange"/> 为 false 时，新建账号和管理员重置口令都不会再打强制改密标记；
    /// 原来的默认 true 保留给单元测试和需要严格策略的调用方。
    /// </summary>
    public UserAccountService(
        IDbContextFactory<AppDbContext> factory,
        AuditService audit,
        bool enforcePasswordChange = true)
    {
        _factory = factory;
        _audit = audit;
        _enforcePasswordChange = enforcePasswordChange;
    }

    // ── 登录 ───────────────────────────────────────────────────────────────

    public async Task<LoginResult> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        string name = (userName ?? string.Empty).Trim();

        await using var db = await _factory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(x => x.UserName == name, ct);

        if (user == null)
        {
            await _audit.LogAsync(name, string.Empty, AuditActions.LoginFailed, string.Empty,
                detail: "unknown user", success: false, ct: ct);
            return new LoginResult(false, null, "AuthErrUnknownUser");
        }

        if (!user.IsActive)
        {
            await _audit.LogAsync(user.UserName, user.Role.ToString(), AuditActions.LoginFailed, string.Empty,
                detail: "account disabled", success: false, ct: ct);
            return new LoginResult(false, null, "AuthErrInactive");
        }

        if (user.LockedUntil is { } lockedUntil && lockedUntil > DateTime.Now)
        {
            int seconds = (int)Math.Ceiling((lockedUntil - DateTime.Now).TotalSeconds);
            await _audit.LogAsync(user.UserName, user.Role.ToString(), AuditActions.LoginFailed, string.Empty,
                detail: "locked", success: false, ct: ct);
            return new LoginResult(false, null, "AuthErrLocked", RemainingSeconds: seconds);
        }

        if (!PasswordHasher.Verify(password ?? string.Empty, user.PasswordHash))
        {
            user.FailedAttempts++;
            bool nowLocked = false;
            if (user.FailedAttempts >= MaxFailedAttempts)
            {
                user.FailedAttempts = 0;
                user.LockedUntil = DateTime.Now + LockDuration;
                nowLocked = true;
            }
            await db.SaveChangesAsync(ct);

            await _audit.LogAsync(user.UserName, user.Role.ToString(), AuditActions.LoginFailed, string.Empty,
                detail: nowLocked ? "locked after repeated failures" : "wrong password", success: false, ct: ct);

            return nowLocked
                ? new LoginResult(false, null, "AuthErrLocked", RemainingSeconds: (int)LockDuration.TotalSeconds)
                : new LoginResult(false, null, "AuthErrBadPassword", AttemptsLeft: MaxFailedAttempts - user.FailedAttempts);
        }

        user.FailedAttempts = 0;
        user.LockedUntil = null;
        user.LastLoginAt = DateTime.Now;
        await db.SaveChangesAsync(ct);

        await _audit.LogAsync(user.UserName, user.Role.ToString(), AuditActions.Login, string.Empty,
            after: user.ToAuditSnapshot(), ct: ct);

        return new LoginResult(true, user);
    }

    // ── 查询 ───────────────────────────────────────────────────────────────

    public async Task<List<AppUser>> ListUsersAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<AppUser?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
    }

    // ── 管理 ───────────────────────────────────────────────────────────────

    public async Task<(bool Ok, string ErrorKey)> CreateUserAsync(
        string actor,
        string userName,
        string displayName,
        UserRole role,
        string password,
        string actorRole = "",
        CancellationToken ct = default)
    {
        string name = (userName ?? string.Empty).Trim();
        if (name.Length < 2 || name.Length > 40) return (false, "AuthErrUserName");
        if (!IsPasswordAcceptable(name, password, out string error)) return (false, error);

        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        if (await db.Users.AnyAsync(x => x.UserName == name, ct))
            return (false, "AuthErrUserExists");

        var user = new AppUser
        {
            UserName = name,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
            PasswordHash = PasswordHasher.Hash(password),
            Role = role,
            IsActive = true,
            MustChangePassword = _enforcePasswordChange,
            CreatedAt = DateTime.Now
        };

        db.Users.Add(user);

        var audit = new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = actor,
            Role = actorRole,
            Action = AuditActions.CreateUser,
            Target = name,
            AfterJson = AuditDiff.ToJson(user.ToAuditSnapshot())
        };
        // 账号与审计同事务：审计写失败则账号不会单独创建成功。
        await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
        await _audit.AnchorAfterLockedCommitAsync(audit, ct);
        return (true, string.Empty);
    }

    public async Task<(bool Ok, string ErrorKey)> UpdateUserAsync(
        string actor,
        int id,
        string displayName,
        UserRole role,
        bool isActive,
        string actorRole = "",
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (user == null) return (false, "AuthErrUserNotFound");

        bool demoting = user.Role == UserRole.Administrator
                        && (role != UserRole.Administrator || !isActive);
        if (demoting && !await HasAnotherActiveAdminAsync(db, user.Id, ct))
            return (false, "AuthErrLastAdmin");

        var before = user.ToAuditSnapshot();

        user.DisplayName = string.IsNullOrWhiteSpace(displayName) ? user.UserName : displayName.Trim();
        user.Role = role;
        user.IsActive = isActive;
        if (!isActive)
        {
            user.FailedAttempts = 0;
            user.LockedUntil = null;
        }

        var audit = new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = actor,
            Role = actorRole,
            Action = AuditActions.UpdateUser,
            Target = user.UserName,
            BeforeJson = AuditDiff.ToJson(before),
            AfterJson = AuditDiff.ToJson(user.ToAuditSnapshot())
        };
        await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
        await _audit.AnchorAfterLockedCommitAsync(audit, ct);
        return (true, string.Empty);
    }

    public async Task<(bool Ok, string ErrorKey)> ResetPasswordAsync(
        string actor,
        int id,
        string newPassword,
        string actorRole = "",
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (user == null) return (false, "AuthErrUserNotFound");
        if (!IsPasswordAcceptable(user.UserName, newPassword, out string error)) return (false, error);

        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.MustChangePassword = _enforcePasswordChange;
        user.FailedAttempts = 0;
        user.LockedUntil = null;

        // 口令本身不入审计，只记「被重置」这件事与受影响账号
        var audit = new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = actor,
            Role = actorRole,
            Action = AuditActions.ResetUserPassword,
            Target = user.UserName,
            Detail = "password reset by administrator"
        };
        await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
        await _audit.AnchorAfterLockedCommitAsync(audit, ct);
        return (true, string.Empty);
    }

    public async Task<(bool Ok, string ErrorKey)> ChangeOwnPasswordAsync(
        int id,
        string oldPassword,
        string newPassword,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (user == null) return (false, "AuthErrUserNotFound");

        if (!PasswordHasher.Verify(oldPassword ?? string.Empty, user.PasswordHash))
            return (false, "AuthErrOldPassword");
        if (!IsPasswordAcceptable(user.UserName, newPassword, out string error)) return (false, error);
        if (PasswordHasher.Verify(newPassword, user.PasswordHash)) return (false, "AuthErrPwdSame");

        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.MustChangePassword = false;
        user.FailedAttempts = 0;
        user.LockedUntil = null;

        var audit = new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = user.UserName,
            Role = user.Role.ToString(),
            Action = AuditActions.ChangeOwnPassword,
            Target = user.UserName
        };
        await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
        await _audit.AnchorAfterLockedCommitAsync(audit, ct);
        return (true, string.Empty);
    }

    public async Task<(bool Ok, string ErrorKey)> DeleteUserAsync(
        string actor,
        int id,
        string actorRole = "",
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (user == null) return (false, "AuthErrUserNotFound");

        if (user.Role == UserRole.Administrator && !await HasAnotherActiveAdminAsync(db, user.Id, ct))
            return (false, "AuthErrLastAdmin");

        var before = user.ToAuditSnapshot();
        db.Users.Remove(user);
        var audit = new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = actor,
            Role = actorRole,
            Action = AuditActions.DeleteUser,
            Target = user.UserName,
            BeforeJson = AuditDiff.ToJson(before)
        };
        await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
        await _audit.AnchorAfterLockedCommitAsync(audit, ct);
        return (true, string.Empty);
    }

    /// <summary>口令策略：长度、不与账号同名、不在弱口令表里。</summary>
    public static bool IsPasswordAcceptable(string userName, string password, out string errorKey)
    {
        string value = (password ?? string.Empty).Trim();

        if (value.Length < MinPasswordLength)
        {
            errorKey = "AuthErrPwdShort";
            return false;
        }
        if (string.Equals(value, userName, StringComparison.OrdinalIgnoreCase))
        {
            errorKey = "AuthErrPwdWeak";
            return false;
        }
        if (WeakPasswords.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            errorKey = "AuthErrPwdWeak";
            return false;
        }

        errorKey = string.Empty;
        return true;
    }

    private static async Task<bool> HasAnotherActiveAdminAsync(AppDbContext db, int excludeId, CancellationToken ct)
        => await db.Users.AnyAsync(
            x => x.Id != excludeId && x.Role == UserRole.Administrator && x.IsActive, ct);
}
