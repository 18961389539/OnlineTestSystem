using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>一条历史效率字符串的审计结果。</summary>
public sealed record EfficiencyAuditEntry(
    string RecId,
    string Sn,
    string RawText,
    EfficiencyTextKind Kind,
    double? ParsedValue,
    string Note);

/// <summary>历史效率数据迁移审计汇总。</summary>
public sealed record EfficiencyAuditResult(
    int BackfilledInvariant,
    int BackfilledCommaDecimal,
    int AmbiguousCount,
    int EmptyCount,
    IReadOnlyList<EfficiencyAuditEntry> AmbiguousEntries,
    IReadOnlyList<EfficiencyAuditEntry> CommaDecimalEntries)
{
    public bool HasAmbiguity => AmbiguousCount > 0;

    /// <summary>生成可交付给维护人员的歧义清单（CSV，带 BOM 便于 Excel 打开）。</summary>
    public string BuildAmbiguousReportCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("RecId,Sn,RawText,Kind,ParsedValue,Note");
        foreach (var e in AmbiguousEntries)
            sb.AppendLine(string.Join(',',
                Csv(e.RecId), Csv(e.Sn), Csv(e.RawText), e.Kind,
                e.ParsedValue?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty,
                Csv(e.Note)));
        return sb.ToString();
    }

    private static string Csv(string text)
        => "\"" + (text ?? string.Empty).Replace("\"", "\"\"") + "\"";
}

/// <summary>
/// 历史效率字符串迁移审计：把 ExportEta 中可无歧义判定的值回填到数值列，
/// 对逗号歧义、超范围或无法解析的数据单独列出，绝不猜测成 0。
/// </summary>
public sealed class EfficiencyMigrationAuditor
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public EfficiencyMigrationAuditor(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    /// <summary>只读审计（不写库），返回需要人工核查的歧义清单。</summary>
    public async Task<EfficiencyAuditResult> AuditAsync(CancellationToken ct = default)
        => await RunAsync(backfill: false, ct);

    /// <summary>审计并回填无歧义的历史记录；歧义行保持 NULL 并单独列出。</summary>
    public async Task<EfficiencyAuditResult> AuditAndBackfillAsync(CancellationToken ct = default)
        => await RunAsync(backfill: true, ct);

    private async Task<EfficiencyAuditResult> RunAsync(bool backfill, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var pending = await db.TestRecords
            .Where(r => r.ExportEfficiencyPct == null)
            .Select(r => new { r.RecId, r.Sn, r.ExportEta })
            .ToListAsync(ct);

        int invariant = 0, comma = 0, ambiguous = 0, empty = 0;
        var ambiguousEntries = new List<EfficiencyAuditEntry>();
        var commaEntries = new List<EfficiencyAuditEntry>();

        foreach (var row in pending)
        {
            double? parsed = EfficiencyValue.TryParseWithKind(row.ExportEta, out var kind);
            switch (kind)
            {
                case EfficiencyTextKind.Empty:
                    empty++;
                    break;

                case EfficiencyTextKind.InvariantDecimal when parsed.HasValue:
                    invariant++;
                    if (backfill)
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"UPDATE testrecord SET ExportEfficiencyPct = {parsed.Value} WHERE RecId = {row.RecId}", ct);
                    break;

                case EfficiencyTextKind.CommaDecimal when parsed.HasValue:
                    comma++;
                    commaEntries.Add(new EfficiencyAuditEntry(
                        row.RecId, row.Sn, row.ExportEta, kind, parsed,
                        "德语小数逗号，已按小数回填；请确认该工位历史区域设置"));
                    if (backfill)
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"UPDATE testrecord SET ExportEfficiencyPct = {parsed.Value} WHERE RecId = {row.RecId}", ct);
                    break;

                default:
                    ambiguous++;
                    ambiguousEntries.Add(new EfficiencyAuditEntry(
                        row.RecId, row.Sn, row.ExportEta, kind, parsed,
                        "逗号分组/小数歧义、超范围或不可解析，未回填；需人工核查"));
                    break;
            }
        }

        return new EfficiencyAuditResult(
            invariant, comma, ambiguous, empty, ambiguousEntries, commaEntries);
    }
}
