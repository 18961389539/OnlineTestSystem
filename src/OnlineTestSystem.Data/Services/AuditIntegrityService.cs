using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public sealed record AuditIntegrityResult(
    bool Success,
    bool Anchored,
    int Checked,
    int Unanchored,
    long? BrokenId,
    string? Failure,
    string? AnchorPath);

/// <summary>
/// 审计完整性校验：逐条重算哈希、核对链连接，再与数据库之外的锚定文件比对。
/// 修改内容、插入、删除链中记录都会定位到第一个异常 Id。
/// </summary>
public sealed class AuditIntegrityService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly AuditAnchorStore? _anchorStore;

    public AuditIntegrityService(IDbContextFactory<AppDbContext> factory, AuditAnchorStore? anchorStore = null)
    {
        _factory = factory;
        _anchorStore = anchorStore;
    }

    public async Task<AuditIntegrityResult> VerifyAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entries = await db.AuditEntries.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!AuditHash.IsValid(entry))
                return Failed(entries.Count, null, entry.Id, "content-hash");

            if (i > 0 && !string.Equals(entry.PrevHash, entries[i - 1].Hash, StringComparison.OrdinalIgnoreCase))
                return Failed(entries.Count, null, entry.Id, "chain-link");
        }

        if (_anchorStore == null)
            return new AuditIntegrityResult(true, false, entries.Count, entries.Count, null, null, null);

        var anchor = await _anchorStore.ReadAsync(ct);
        if (anchor == null)
        {
            // 文件存在但解析失败，说明锚定被破坏；文件不存在只能标记为“未锚定”。
            if (File.Exists(_anchorStore.Path))
                return Failed(entries.Count, true, null, "anchor-unreadable");
            return new AuditIntegrityResult(true, false, entries.Count, entries.Count, null, null, _anchorStore.Path);
        }

        if (anchor.BaselineId > 0 && entries.Count > 0)
        {
            var first = entries[0];
            if (first.Id <= anchor.BaselineId)
                return Failed(entries.Count, true, first.Id, "baseline-overlap");

            if (string.IsNullOrEmpty(anchor.BaselineHash))
            {
                // 清空后的新链：允许从任意 Id 重新开始，但第一条必须是链首。
                if (!string.IsNullOrEmpty(first.PrevHash))
                    return Failed(entries.Count, true, first.Id, "baseline-link");
            }
            else
            {
                if (first.Id != anchor.BaselineId + 1)
                    return Failed(entries.Count, true, first.Id, "chain-start-gap");
                if (!string.Equals(first.PrevHash, anchor.BaselineHash, StringComparison.OrdinalIgnoreCase))
                    return Failed(entries.Count, true, first.Id, "baseline-link");
            }
        }
        else if (anchor.BaselineId == 0 && entries.Count > 0)
        {
            var first = entries[0];
            if (first.Id != 1)
                return Failed(entries.Count, true, first.Id, "chain-start-missing");
            if (!string.IsNullOrEmpty(first.PrevHash))
                return Failed(entries.Count, true, first.Id, "chain-start-link");
        }

        if (anchor.LastId > 0)
        {
            var head = entries.FirstOrDefault(x => x.Id == anchor.LastId);
            if (head == null)
            {
                // 全量清理后没有再写入：锚定头就是清理基线，允许 DB 为空。
                if (entries.Count == 0
                    && string.IsNullOrEmpty(anchor.LastHash)
                    && anchor.BaselineId == anchor.LastId)
                {
                    return new AuditIntegrityResult(true, true, 0, 0, null, null, _anchorStore.Path);
                }
                return Failed(entries.Count, true, null, "anchor-head-missing");
            }

            if (string.IsNullOrEmpty(anchor.LastHash)
                || !string.Equals(head.Hash, anchor.LastHash, StringComparison.OrdinalIgnoreCase))
                return Failed(entries.Count, true, head.Id, "anchor-head-mismatch");

            int unanchored = entries.Count(x => x.Id > anchor.LastId);
            return new AuditIntegrityResult(true, true, entries.Count, unanchored, null, null, _anchorStore.Path);
        }

        if (entries.Count > 0)
            return Failed(entries.Count, true, entries[0].Id, "anchor-empty-but-entries");

        return new AuditIntegrityResult(true, true, 0, 0, null, null, _anchorStore.Path);
    }

    private static AuditIntegrityResult Failed(int checkedCount, bool? anchored, long? brokenId, string failure)
        => new(false, anchored ?? false, checkedCount, checkedCount, brokenId, failure, null);
}
