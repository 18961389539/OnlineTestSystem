using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 审计写入门面：自动带上当前会话的用户与角色，
/// 页面与 ViewModel 只描述「做了什么」，不必到处传用户名。
/// </summary>
public sealed class AuditLogger
{
    private readonly AuditService _audit;
    private readonly SessionService _session;

    public AuditLogger(AuditService audit, SessionService session)
    {
        _audit = audit;
        _session = session;
    }

    public Task LogAsync(
        string action,
        string target = "",
        object? before = null,
        object? after = null,
        string? detail = null,
        bool success = true)
        => _audit.LogAsync(
            _session.UserName,
            _session.RoleName,
            action,
            target,
            before,
            after,
            detail,
            success);

    public Task LogAsync(AuditEntry entry)
    {
        entry.UserName = _session.UserName;
        entry.Role = _session.RoleName;
        return _audit.AddAsync(entry);
    }

    /// <summary>只创建一个待写入的审计条目，由业务事务统一提交。</summary>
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
            UserName = _session.UserName,
            Role = _session.RoleName,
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
