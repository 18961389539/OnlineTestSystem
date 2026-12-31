using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 导出分批读取器：按冻结的 rowid 上界与 (AddTime, RecId) 游标顺序读取完整导出字段，
/// 每批 500～1000 条，只投影导出真正需要的列（排除 SamplePointsJson 等原始采样大字段），
/// 批次处理完即可回收，避免一次性把全部记录装入内存。
/// </summary>
public sealed class ExportBatchReader
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ITestRecordIndexBackfillState? _backfillState;

    public ExportBatchReader(
        IDbContextFactory<AppDbContext> factory,
        ITestRecordIndexBackfillState? backfillState = null)
    {
        _factory = factory;
        _backfillState = backfillState;
    }

    /// <summary>
    /// 只保留 Excel/CSV 导出与 TestReportDataBuilder.BuildMeasurements 需要的字段。
    /// SamplePointsJson、报告与操作员等无关列不加载，配电记录大字段不会进入导出批次。
    /// </summary>
    internal static readonly Expression<Func<TestRecord, TestRecord>> ExportProjection = x => new TestRecord
    {
        RecId = x.RecId,
        Sn = x.Sn,
        ModelName = x.ModelName,
        LineNum = x.LineNum,
        AddTime = x.AddTime,
        TestValue = x.TestValue,
        Standard = x.Standard,
        Unit = x.Unit,
        SpecSnapshotJson = x.SpecSnapshotJson,
        TestOpenPower = x.TestOpenPower,
        TestOpenCurrent = x.TestOpenCurrent,
        TestQ = x.TestQ,
        TestOpenVac = x.TestOpenVac,
        TestOpenP2 = x.TestOpenP2,
        TestOpenEta = x.TestOpenEta,
        TestP2 = x.TestP2,
        TestEta = x.TestEta,
        TestCur1 = x.TestCur1,
        TestPow1 = x.TestPow1,
        TestQ1 = x.TestQ1,
        TestVacuum1 = x.TestVacuum1,
        ExportP = x.ExportP,
        ExportEta = x.ExportEta,
        ExportEfficiencyPct = x.ExportEfficiencyPct,
        ExportAirWatts = x.ExportAirWatts,
        TestVacuum = x.TestVacuum,
        TestVacPower = x.TestVacPower,
        TestVacCurrent = x.TestVacCurrent,
        TestVacQ = x.TestVacQ,
        TestVacP2 = x.TestVacP2,
        TestVacEta = x.TestVacEta
    };

    /// <summary>
    /// 按 (AddTime DESC, RecId DESC) 游标分批读取冻结范围内的记录。
    /// 读取过程中新增/补存记录（rowid 大于 maxRowId）不会进入结果，也不会造成重复或遗漏。
    /// </summary>
    public async IAsyncEnumerable<IReadOnlyList<TestRecord>> ReadAsync(
        HistoryRecordQuery query,
        long maxRowId,
        int batchSize = ExportPolicy.BatchSize,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int size = Math.Clamp(batchSize, 1, 1000);
        if (_backfillState is { IsComplete: false } && OnlineTestRepository.HasDerivedFilter(query))
        {
            // 回填未完成：派生列筛选不能在 SQL 中下推，逐行在内存补算后流式过滤，保证导出与列表口径一致。
            await foreach (var compatible in ReadCompatibleAsync(query, maxRowId, size, ct).WithCancellation(ct))
                yield return compatible;
            yield break;
        }

        HistoryRecordCursor? cursor = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            List<TestRecord> batch;
            await using (var db = await _factory.CreateDbContextAsync(ct))
            {
                var q = OnlineTestRepository.BuildFrozenRecordQuery(db, query, maxRowId);
                if (cursor is { } c)
                {
                    DateTime lastTime = c.AddTime;
                    string lastId = c.RecId;
                    q = q.Where(x => x.AddTime < lastTime
                        || (x.AddTime == lastTime && string.Compare(x.RecId, lastId) < 0));
                }

                batch = await q
                    .OrderByDescending(x => x.AddTime)
                    .ThenByDescending(x => x.RecId)
                    .Take(size)
                    .Select(ExportProjection)
                    .ToListAsync(ct);
            }

            if (batch.Count == 0) yield break;

            var last = batch[^1];
            cursor = new HistoryRecordCursor(last.AddTime, last.RecId);
            yield return batch;

            if (batch.Count < size) yield break;
        }
    }
    private async IAsyncEnumerable<IReadOnlyList<TestRecord>> ReadCompatibleAsync(
        HistoryRecordQuery query,
        long maxRowId,
        int size,
        [EnumeratorCancellation] CancellationToken ct)
    {
        int scanSize = Math.Max(size, 256);
        HistoryRecordCursor? cursor = null;
        var pending = new Queue<TestRecord>();
        bool exhausted = false;

        while (true)
        {
            while (!exhausted && pending.Count < size)
            {
                ct.ThrowIfCancellationRequested();
                List<TestRecord> scanned;
                await using (var db = await _factory.CreateDbContextAsync(ct))
                {
                    var q = OnlineTestRepository.BuildFrozenRecordQuery(db, query, maxRowId, includeDerived: false);
                    if (cursor is { } c)
                    {
                        DateTime t = c.AddTime;
                        string id = c.RecId;
                        q = q.Where(x => x.AddTime < t
                            || (x.AddTime == t && string.Compare(x.RecId, id) < 0));
                    }
                    scanned = await q
                        .OrderByDescending(x => x.AddTime)
                        .ThenByDescending(x => x.RecId)
                        .Take(scanSize)
                        .Select(ExportProjection)
                        .ToListAsync(ct);
                }

                if (scanned.Count == 0)
                {
                    exhausted = true;
                    break;
                }
                cursor = new HistoryRecordCursor(scanned[^1].AddTime, scanned[^1].RecId);
                foreach (var row in scanned)
                {
                    if (OnlineTestRepository.MatchesDerivedFilter(row, query))
                        pending.Enqueue(row);
                }
                if (scanned.Count < scanSize) exhausted = true;
            }

            if (pending.Count == 0) yield break;
            var batch = new List<TestRecord>(size);
            while (pending.Count > 0 && batch.Count < size)
                batch.Add(pending.Dequeue());
            yield return batch;
        }
    }

}
