using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 当前登录会话：谁在线、什么角色、空闲多久。
/// 权限判断统一走 <see cref="Has"/>，页面与 ViewModel 不自己比角色，
/// 这样以后加角色或收紧权限只改一处。
/// </summary>
public sealed class SessionService
{
    public AppUser? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser != null;

    /// <summary>会话因空闲被锁定：仍显示当前用户，但敏感操作必须重新登录。</summary>
    public bool IsLocked { get; private set; }

    public UserRole Role => CurrentUser?.Role ?? UserRole.Operator;

    public string UserName => CurrentUser?.UserName ?? string.Empty;

    public string DisplayName => string.IsNullOrWhiteSpace(CurrentUser?.DisplayName)
        ? UserName
        : CurrentUser!.DisplayName;

    public string RoleName => CurrentUser?.Role.ToString() ?? nameof(UserRole.Operator);

    public DateTime LastActivityAt { get; private set; } = DateTime.Now;

    /// <summary>空闲多久后锁定；0 表示不锁。</summary>
    public int TimeoutMinutes { get; set; } = 15;

    public event Action? Changed;

    public void SignIn(AppUser user)
    {
        CurrentUser = user;
        IsLocked = false;
        LastActivityAt = DateTime.Now;
        Changed?.Invoke();
    }

    /// <summary>标记口令已修改（强制改密后调用），不必重新登录。</summary>
    public void RefreshUser(AppUser user)
    {
        CurrentUser = user;
        Changed?.Invoke();
    }

    public void SignOut()
    {
        CurrentUser = null;
        IsLocked = false;
        Changed?.Invoke();
    }

    public void Lock()
    {
        if (CurrentUser == null || IsLocked) return;
        IsLocked = true;
        Changed?.Invoke();
    }

    public void Touch() => LastActivityAt = DateTime.Now;

    public bool IsExpired
        => CurrentUser != null
           && !IsLocked
           && TimeoutMinutes > 0
           && DateTime.Now - LastActivityAt > TimeSpan.FromMinutes(TimeoutMinutes);

    public bool Has(AppPermission permission)
        => CurrentUser != null && !IsLocked && RolePermissions.Has(Role, permission);

    public bool HasAny(AppPermission permissions)
        => CurrentUser != null && !IsLocked && RolePermissions.HasAny(Role, permissions);
}
