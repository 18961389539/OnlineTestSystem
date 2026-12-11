using System.Text;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 审计写入与查询。所有「谁改了什么」都走这里，口令类字段由调用方负责排除
/// （<see cref="AppUser.ToAuditSnapshot"/> 已刻意不含哈希）。
///
/// 每条审计带 SHA-256 链哈希；链头定期写入数据库之外的锚定文件。
/// 关键配置变更通过 <see cref="AuditChain.AttachAsync"/> 与业务数据共用一次 SaveChanges，
/// 这样审计写不进去时业务变更也会随事务一起回滚。
/// </summary>
public sealed class AuditService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly AuditAnchorStore? _anchorStore;

    public AuditService(IDbContextFactory<AppDbContext> factory, AuditAnchorStore? anchorStore = null)
    {
        _factory = factory;
        _anchorStore = anchorStore;
    }

    public event Action<Exception>? AnchorWriteFailed;

    public Task LogAsync(
        string userName,
        string role,
        string action,
        string target = "",
        object? before = null,
        object? after = null,
        string? detail = null,
        bool success = true,
        CancellationToken ct = default)
        => AddAsync(new AuditEntry
        {
            Timestamp = DateTime.Now,
            UserName = userName ?? string.Empty,
            Role = role ?? string.Empty,
            Action = action,
            Target = target ?? string.Empty,
            BeforeJson = AuditDiff.ToJson(before),
            AfterJson = AuditDiff.ToJson(after),
            Detail = detail,
            Success = success
        }, ct);

    public async Task AddAsync(AuditEntry entry, CancellationToken ct = default)
    {
        using var write = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await AuditChain.AttachAsync(db, entry, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await AnchorCoreAsync(entry, ct);
    }

    /// <summary>业务事务提交后调用，把链头写到数据库之外的锚定文件。失败只影响锚定，不影响已提交的业务。</summary>
    public async Task AnchorAsync(AuditEntry entry, CancellationToken ct = default)
    {
        using var write = await DatabaseWriteGate.EnterAuditAsync(ct);
        await AnchorCoreAsync(entry, ct);
    }

    /// <summary>调用方已持有 DatabaseWriteGate 审计门闩时使用，避免重复等待。</summary>
    internal Task AnchorAfterLockedCommitAsync(AuditEntry entry, CancellationToken ct = default)
        => AnchorCoreAsync(entry, ct);

    private async Task AnchorCoreAsync(AuditEntry entry, CancellationToken ct)
    {
        if (_anchorStore == null || entry.Id <= 0 || string.IsNullOrEmpty(entry.Hash)) return;

        try
        {
            var read = await _anchorStore.ReadDetailedAsync(ct);
            if (read.IsUnreadable)
            {
                // 锚定文件在但读不出来：绝不能覆盖。覆盖等于用当前库的链头给可能被改过的历史背书，
                // 把「锚定被破坏」洗成「从未锚定」。只能停止推进并如实上报。
                AnchorWriteFailed?.Invoke(new InvalidDataException(
                    $"Audit anchor '{_anchorStore.Path}' is unreadable ({read.Problem}); anchoring is frozen so the tamper evidence stays intact."));
                return;
            }

            var previous = read.Anchor;
            if (previous is { LastId: > 0 }
                && (previous.LastId > entry.Id
                    || previous.LastId == entry.Id
                       && !string.Equals(previous.LastHash, entry.Hash, StringComparison.OrdinalIgnoreCase)))
                return;

            // 锚定只会向前推进：如果已有链头在库里找不到或哈希不一致，
            // 说明历史可能被删/改，此时绝不能把锚定直接改写成当前库的链头。
            if (previous is { LastId: > 0 } && !string.IsNullOrEmpty(previous.LastHash))
            {
                await using var db = await _factory.CreateDbContextAsync(ct);
                var anchoredHead = await db.AuditEntries.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == previous.LastId, ct);
                if (anchoredHead == null
                    || !string.Equals(anchoredHead.Hash, previous.LastHash, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            await _anchorStore.WriteAsync(new AuditAnchor(
                LastId: entry.Id,
                LastHash: entry.Hash,
                Timestamp: DateTime.Now,
                BaselineId: previous?.BaselineId ?? 0,
                BaselineHash: previous?.BaselineHash ?? string.Empty), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 锚定失败不能反过来把业务回滚；完整性校验会显示“锚定落后/缺失”。
            AnchorWriteFailed?.Invoke(ex);
        }
    }

    /// <summary>启动时补齐旧审计的哈希链并刷新锚定。</summary>
    public async Task EnsureChainAsync(CancellationToken ct = default)
    {
        using var write = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        bool needsBackfill = await db.AuditEntries.AnyAsync(x => x.Hash == string.Empty, ct);
        if (!needsBackfill) return;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await AuditChain.EnsureAsync(db, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // 只在「确实没有锚定」时建立初始链头；已有锚定必须保持不变，否则会掩盖历史被删改。
        // 锚定存在但读不出来时同样不能重建 —— 那正是篡改的痕迹。
        if (_anchorStore != null)
        {
            var read = await _anchorStore.ReadDetailedAsync(ct);
            if (read.IsUnreadable)
            {
                AnchorWriteFailed?.Invoke(new InvalidDataException(
                    $"Audit anchor '{_anchorStore.Path}' is unreadable ({read.Problem}); the initial anchor was not recreated."));
                return;
            }

            if (read.Status == AuditAnchorReadStatus.Missing)
            {
                var last = await AuditChain.LastAsync(db, ct);
                if (last != null) await AnchorCoreAsync(last, ct);
            }
        }
    }

    /// <summary>按天清理旧审计；返回删除条数。删除前把最后一条被删记录写成锚定基线。</summary>
    public async Task<int> PruneAsync(int retentionDays, CancellationToken ct = default)
    {
        if (retentionDays <= 0) return 0;

        DateTime cutoff = DateTime.Now.AddDays(-retentionDays);
        // 自动清理不能抛：锚定异常时跳过本轮，只记告警，否则维护任务每轮启动都失败。
        int deleted = await ClearAsync(cutoff, ct, requireIntactAnchor: false);
        if (deleted > 0)
        {
            await LogAsync("system", "system", AuditActions.AuditRetention, "audit_entry",
                detail: $"{deleted} entry(s) older than {retentionDays} day(s) removed", ct: ct);
        }
        return deleted;
    }

    /// <summary>按时间倒序查询。To 含当天整天（到次日 00:00 之前），避免默认截止值截断当天记录。</summary>
    public async Task<List<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        IQueryable<AuditEntry> q = db.AuditEntries.AsNoTracking();

        if (query.From.HasValue)
        {
            var from = query.From.Value.Date;
            q = q.Where(x => x.Timestamp >= from);
        }
        if (query.To.HasValue)
        {
            var to = query.To.Value.Date.AddDays(1);
            q = q.Where(x => x.Timestamp < to);
        }
        if (!string.IsNullOrWhiteSpace(query.UserName))
        {
            string term = query.UserName.Trim();
            q = q.Where(x => x.UserName.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            q = q.Where(x => x.Action == query.Action);
        }
        if (!string.IsNullOrWhiteSpace(query.Target))
        {
            string target = query.Target.Trim();
            q = q.Where(x => x.Target == target);
        }

        return await q
            .OrderByDescending(x => x.Timestamp)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(query.MaxRows, 1, 5000))
            .ToListAsync(ct);
    }

    public async Task<List<string>> GetUserNamesAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.AuditEntries.AsNoTracking()
            .Select(x => x.UserName)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(ct);
    }

    /// <summary>
    /// 清理审计流水；before 为空表示全部清空。调用方必须先做管理员鉴权。
    /// 删除前把最后一条被删记录写成锚定基线，避免清理之后整条链无法校验。
    /// </summary>
    /// <param name="requireIntactAnchor">
    /// true（默认，界面手动清空）：锚定读不出来或与库内链头对不上时抛异常，拒绝清空。
    /// false（自动保留期清理）：同样拒绝，但只记告警并返回 0，不能因为审计异常把应用卡死。
    /// </param>
    public async Task<int> ClearAsync(DateTime? before = null, CancellationToken ct = default, bool requireIntactAnchor = true)
    {
        using var write = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await AuditChain.EnsureAsync(db, ct);
        var entries = await db.AuditEntries.OrderBy(x => x.Id).ToListAsync(ct);

        var targets = before.HasValue
            ? entries.Where(x => x.Timestamp < before.Value).ToList()
            : entries.ToList();

        if (targets.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return 0;
        }

        // 真正要删数据了，先确认锚定没被动过。
        // 锚定读不出来却照常清空，等于拿「当前链头」给一段可能已被篡改的历史背书：
        // 事后既证明不了被改过，也找不回原链头。篡改者最希望的就是让系统自己把证据删掉。
        if (_anchorStore != null)
        {
            string? problem = null;
            var anchorRead = await _anchorStore.ReadDetailedAsync(ct);

            if (anchorRead.IsUnreadable)
            {
                problem = $"Audit anchor '{_anchorStore.Path}' is unreadable ({anchorRead.Problem}).";
            }
            else if (anchorRead.Anchor is { LastId: > 0 } anchor)
            {
                var anchoredHead = entries.FirstOrDefault(x => x.Id == anchor.LastId);
                if (anchoredHead == null
                    || !string.Equals(anchoredHead.Hash, anchor.LastHash, StringComparison.OrdinalIgnoreCase))
                {
                    problem = $"Audit chain head does not match the anchor at id {anchor.LastId}.";
                }
            }

            if (problem != null)
            {
                if (requireIntactAnchor)
                    throw new InvalidOperationException($"{problem} Clearing would erase the tamper evidence.");

                AnchorWriteFailed?.Invoke(new InvalidOperationException($"{problem} Retention prune was skipped."));
                await tx.RollbackAsync(ct);
                return 0;
            }
        }

        var lastDeleted = targets[^1];
        var remaining = entries.Except(targets).ToList();
        bool clearsAll = remaining.Count == 0;
        var head = clearsAll ? lastDeleted : remaining[^1];

        db.AuditEntries.RemoveRange(targets);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (_anchorStore != null)
        {
            try
            {
                // 部分清理时链头仍是最后一条未删记录；全部清空后链从“空链”重新开始。
                await _anchorStore.WriteAsync(new AuditAnchor(
                    LastId: head.Id,
                    LastHash: clearsAll ? string.Empty : head.Hash,
                    Timestamp: DateTime.Now,
                    BaselineId: lastDeleted.Id,
                    BaselineHash: clearsAll ? string.Empty : lastDeleted.Hash), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 锚定失败不影响已提交的清理
                AnchorWriteFailed?.Invoke(ex);
            }
        }

        return targets.Count;
    }

    /// <summary>审计 CSV 的表头与状态词；由界面按当前语言传入，数据层不依赖本地化资源。</summary>
    public sealed record AuditCsvLabels(
        string Timestamp,
        string User,
        string Role,
        string Action,
        string Target,
        string Success,
        string ChangedFields,
        string Detail,
        string Yes,
        string No);

    public static string BuildCsv(
        IEnumerable<AuditEntry> entries,
        AuditCsvLabels? labels = null,
        Func<string, string>? actionLabel = null,
        Func<string?, string?>? detailLabel = null,
        Func<string, string>? fieldLabel = null,
        Func<string, string?, string>? fieldValue = null)
    {
        labels ??= new AuditCsvLabels(
            "Timestamp", "User", "Role", "Action", "Target",
            "Success", "ChangedFields", "Detail", "yes", "no");

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', new[]
        {
            labels.Timestamp, labels.User, labels.Role, labels.Action, labels.Target,
            labels.Success, labels.ChangedFields, labels.Detail
        }.Select(Csv.Escape)));

        foreach (var entry in entries)
        {
            var changes = AuditDiff.Compare(entry.BeforeJson, entry.AfterJson);
            string changed = changes.Count == 0
                ? string.Empty
                : string.Join(" | ", changes.Select(c =>
                {
                    string key = fieldLabel?.Invoke(c.Key) ?? c.Key;
                    string before = fieldValue?.Invoke(c.Key, c.Before) ?? c.Before ?? "—";
                    string after = fieldValue?.Invoke(c.Key, c.After) ?? c.After ?? "—";
                    return $"{key}: {before} → {after}";
                }));

            sb.Append(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")).Append(',')
              .Append(Csv.Escape(entry.UserName)).Append(',')
              .Append(Csv.Escape(entry.Role)).Append(',')
              .Append(Csv.Escape(actionLabel?.Invoke(entry.Action) ?? entry.Action)).Append(',')
              .Append(Csv.Escape(entry.Target)).Append(',')
              .Append(entry.Success ? labels.Yes : labels.No).Append(',')
              .Append(Csv.Escape(changed)).Append(',')
              .Append(Csv.Escape(detailLabel?.Invoke(entry.Detail) ?? entry.Detail)).AppendLine();
        }
        return sb.ToString();
    }
}
