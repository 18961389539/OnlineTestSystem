using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 变更记录写入门面：单机模式没有登录会话，统一写入固定的本机身份（<see cref="LocalUser"/>）。
/// 页面与 ViewModel 只描述「做了什么」，不必到处传用户名。
/// </summary>
public sealed class AuditLogger
{
    private readonly AuditService _audit;

    public AuditLogger(AuditService audit)
    {
        _audit = audit;
    }

    public Task LogAsync(
        string action,
        string target = "",
        object? before = null,
        object? after = null,
        string? detail = null,
        bool success = true)
        => _audit.LogAsync(
            LocalUser.UserName,
            LocalUser.Role,
            action,
            target,
            before,
            after,
            detail,
            success);

    public Task LogAsync(AuditEntry entry)
    {
        entry.UserName = LocalUser.UserName;
        entry.Role = LocalUser.Role;
        return _audit.AddAsync(entry);
    }

    /// <summary>只创建一个待写入的变更记录条目，由业务事务统一提交。</summary>
    public AuditEntry Create(
        string action,
        string target = "",
        object? before = null,
        object? after = null,
        string? detail = null,
        bool success = true)
        => new()
        {
            Timestamp = DateTime.Now,
            UserName = LocalUser.UserName,
            Role = LocalUser.Role,
            Action = action,
            Target = target ?? string.Empty,
            BeforeJson = AuditDiff.ToJson(before),
            AfterJson = AuditDiff.ToJson(after),
            Detail = detail,
            Success = success
        };

    /// <summary>业务事务提交后刷新外部锚定；失败只影响锚定，不回滚业务。</summary>
    public Task AnchorAsync(AuditEntry entry) => _audit.AnchorAsync(entry);
}
