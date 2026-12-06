using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>审计哈希链的公共操作：补链、取链头、把审计挂到业务 DbContext 上。</summary>
public static class AuditChain
{
    /// <summary>
    /// 给升级前没有哈希的旧审计补链。只在检测到空哈希时整表重算一次。
    /// 不在这里 SaveChanges，由调用方决定与业务变更同事务提交。
    /// </summary>
    public static async Task EnsureAsync(AppDbContext db, CancellationToken ct = default)
    {
        bool hasUnhashed = await db.AuditEntries.AnyAsync(x => x.Hash == string.Empty, ct);
        if (!hasUnhashed) return;

        var entries = await db.AuditEntries.OrderBy(x => x.Id).ToListAsync(ct);
        string previous = string.Empty;
        foreach (var entry in entries)
        {
            entry.PrevHash = previous;
            entry.Hash = AuditHash.Compute(entry);
            previous = entry.Hash;
        }
    }

    /// <summary>
    /// 把新审计挂到指定 DbContext（不保存）。已加入但未提交的审计也会参与链，
    /// 因此同一事务里连续追加多条审计时能正确串起来。
    /// </summary>
    public static async Task AttachAsync(AppDbContext db, AuditEntry entry, CancellationToken ct = default)
    {
        await EnsureAsync(db, ct);

        var added = db.ChangeTracker.Entries<AuditEntry>()
            .Where(x => x.State == EntityState.Added)
            .Select(x => x.Entity)
            .ToList();

        string previous;
        if (added.Count > 0)
        {
            previous = added[^1].Hash;
        }
        else
        {
            // EnsureAsync 可能刚给旧记录补了哈希但还没保存，优先取跟踪到的最后一条。
            var trackedLast = db.ChangeTracker.Entries<AuditEntry>()
                .Select(x => x.Entity)
                .OrderBy(x => x.Id)
                .LastOrDefault();

            var dbLast = await db.AuditEntries
                .AsNoTracking()
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync(ct);

            previous = trackedLast?.Hash ?? dbLast?.Hash ?? string.Empty;
        }

        entry.PrevHash = previous;
        entry.Hash = AuditHash.Compute(entry);
        db.AuditEntries.Add(entry);
    }

    public static async Task<AuditEntry?> LastAsync(AppDbContext db, CancellationToken ct = default)
        => await db.AuditEntries.AsNoTracking().OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
}
