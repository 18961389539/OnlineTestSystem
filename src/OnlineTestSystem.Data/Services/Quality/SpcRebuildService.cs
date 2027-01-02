using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

using static OnlineTestSystem.Data.Services.QualityAnalysisShared;

namespace OnlineTestSystem.Data.Services;

public sealed record SpcRefreshResult(SpcWindowState State, bool Rebuilt, int RowsLoaded);

/// <summary>
/// 从 SQLite 加载轻量投影，并维护 SpcWindowState 的增量更新/自动重建判定。
/// 正常新增一台产品只查询：
/// 1) 窗口内总行数（COUNT*）；
/// 2) 水位线之后的新增行投影（通常 1 行）。
/// 只有范围变化、缓存损坏、删除/归档、乱序补存、配方版本新增等场景才回退全量重建。
/// </summary>
public sealed class SpcRebuildService
{
    public const string CurrentAnalyzerVersion = "spc-incremental-v2";

    private readonly IDbContextFactory<AppDbContext> _factory;

    public SpcRebuildService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    internal static IQueryable<TestRecord> ScopeQuery(AppDbContext db, QualityQuery query)
        => FilterRecordsInRange(db.TestRecords.AsNoTracking(), query);

    /// <summary>只读取 SPC 需要的列，排除采样 JSON、报告/操作员/环境/设备等大字段。</summary>
    private static IQueryable<TestRecord> ProjectRows(IQueryable<TestRecord> query)
        => query
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId)
            .Select(x => new TestRecord
            {
                RecId = x.RecId,
                Sn = x.Sn,
                ModelName = x.ModelName,
                LineNum = x.LineNum,
                AddTime = x.AddTime,
                TestValue = x.TestValue,
                TestVerdict = x.TestVerdict,
                VerdictReasonCode = x.VerdictReasonCode,
                Standard = x.Standard,
                SpecSnapshotJson = x.SpecSnapshotJson,
                Unit = x.Unit,
                TestQ = x.TestQ,
                TestOpenPower = x.TestOpenPower,
                TestOpenCurrent = x.TestOpenCurrent,
                TestOpenVac = x.TestOpenVac,
                TestOpenP2 = x.TestOpenP2,
                TestOpenEta = x.TestOpenEta,
                ExportP = x.ExportP,
                ExportEfficiencyPct = x.ExportEfficiencyPct,
                ExportEta = x.ExportEta,
                ExportAirWatts = x.ExportAirWatts,
                TestVacuum = x.TestVacuum,
                TestVacPower = x.TestVacPower,
                TestVacCurrent = x.TestVacCurrent,
                TestVacQ = x.TestVacQ,
                TestVacP2 = x.TestVacP2,
                TestVacEta = x.TestVacEta
            });

    public async Task<List<SpcRecordProjection>> LoadProjectionsAsync(
        AppDbContext db,
        QualityQuery query,
        CancellationToken ct = default)
    {
        var rows = await ProjectRows(ScopeQuery(db, query))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var result = new List<SpcRecordProjection>(rows.Count);
        foreach (var row in rows)
            result.Add(SpcRecordProjection.FromRecord(row));
        return result;
    }

    public async Task<SpcRefreshResult> RefreshAsync(
        AppDbContext db,
        SpcStateStore store,
        string scopeKey,
        QualityQuery query,
        string analyzerVersion,
        string settingsKey,
        CancellationToken ct = default)
    {
        if (store.TryLoad(scopeKey, out var state) && state != null
            && IsCompatible(state, scopeKey, query, analyzerVersion))
        {
            int dbCount = await ScopeQuery(db, query).CountAsync(ct).ConfigureAwait(false);

            if (state.Records.Count == 0)
            {
                if (dbCount == 0)
                {
                    state.SettingsKey = settingsKey;
                    return new SpcRefreshResult(state, Rebuilt: false, RowsLoaded: 0);
                }
            }
            else
            {
                DateTime maxTime = state.Records[^1].AddTime;
                var tailRows = await ProjectRows(ScopeQuery(db, query).Where(x => x.AddTime > maxTime))
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                var newRecords = new List<SpcRecordProjection>();
                foreach (var row in tailRows)
                {
                    var projection = SpcRecordProjection.FromRecord(row);
                    if (state.ContainsRecId(projection.RecId)) continue;
                    newRecords.Add(projection);
                }

                // 计数一致说明只是在窗口末尾追加了新记录；删除/归档、补存旧记录、
                // 乱序写入都会让计数对不上，统一回退全量重建。
                if (dbCount == state.Records.Count + newRecords.Count)
                {
                    bool versionAdded = newRecords.Any(x =>
                        x.IsFormal && !state.ContainsVersion(x.ModelName, x.SpecVersionKey));
                    if (!versionAdded)
                    {
                        if (newRecords.Count > 0)
                        {
                            state.Append(newRecords);
                            store.Append(scopeKey, state, newRecords);
                        }
                        state.SettingsKey = settingsKey;
                        return new SpcRefreshResult(state, Rebuilt: false, RowsLoaded: tailRows.Count);
                    }
                }
            }
        }

        var projections = await LoadProjectionsAsync(db, query, ct).ConfigureAwait(false);
        var rebuilt = SpcWindowState.Create(
            scopeKey, query.RangeStart, query.RangeEndExclusive, projections, analyzerVersion);
        rebuilt.SettingsKey = settingsKey;
        store.Save(scopeKey, rebuilt);
        return new SpcRefreshResult(rebuilt, Rebuilt: true, RowsLoaded: projections.Count);
    }

    private static bool IsCompatible(
        SpcWindowState state, string scopeKey, QualityQuery query, string analyzerVersion)
    {
        if (state.SchemaVersion != SpcWindowState.CurrentSchemaVersion) return false;
        if (!string.Equals(state.ScopeKey, scopeKey, StringComparison.Ordinal)) return false;
        if (!string.Equals(state.AnalyzerVersion, analyzerVersion, StringComparison.Ordinal)) return false;
        if (state.RangeStart != query.RangeStart || state.RangeEndExclusive != query.RangeEndExclusive)
            return false;
        return state.DatabaseRecordCount == state.Records.Count;
    }
}
