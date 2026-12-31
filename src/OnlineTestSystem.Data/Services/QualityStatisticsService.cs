using Microsoft.EntityFrameworkCore;
using System.Globalization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

using RecordWithItems = OnlineTestSystem.Data.Services.QualityRecordWithItems;
using static OnlineTestSystem.Data.Services.QualityAnalysisShared;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 质量统计：产量/良率分组、NG 原因 Pareto、过程能力（Cp/Cpk/Pp/Ppk）与节拍。
///
/// 口径说明（界面上也会标注，避免现场误读）：
/// · 良率 = OK 台数 / 总台数；判定直接取记录里的 TestValue，不重算。
/// · NG 原因按「超差项」统计：一台机器多项超差计多次，因此 Pareto 各项占比之和为 100%。
///   记录缺少有效规格快照时无法定位超差项，归入 Unknown。
/// · 过程能力按每条记录自己的规格快照分组计算，每组用该组冻结的限值；
///   Cpk 用移动极差估计组内标准差，Ppk 用整体标准差。
/// · 节拍只统计相邻两台的正常间隔，超过阈值（默认 10 分钟）视为停线单独计，不拉低平均节拍。
///
/// 性能口径（质量页每次进入都会重新拉一次统计）：
/// · 计数与分桶（小时/班次/天/机型）下推 SQL GROUP BY，只回传「桶 + 总数 + OK 数」的少量行；
/// · 明细只投影 Cpk / NG 原因 / 节拍 / 数据健康真正需要的数值列与规格快照，
///   SamplePointsJson、报告与操作员字段等大字段不查；
/// · 规格快照每条只解析一次，测量项在 NG 原因与过程能力之间共用，不再各自重建；
/// · 结果按「查询条件 + 数据版本（区间最大 AddTime）」缓存，数据没变时反复进出页签直接命中。
/// </summary>
public class QualityStatisticsService
{
    public const int DefaultShiftStartHour = 8;
    public const int DefaultShiftLengthHours = 12;
    public const int RecommendedCapabilitySamples = 30;
    public const double DefaultIdleThresholdSeconds = 600;

    /// <summary>移动极差法常数：MRbar / d2，d2(2) = 1.128。</summary>
    private const double MovingRangeConstant = 1.128;

    /// <summary>与 <see cref="QualityAnalysisShared.IsOk(string?)"/> 等价的 SQL 判定值（忽略大小写）。</summary>
    private const string OkValueLower = "ok";

    /// <summary>分层结果缓存上限：只保留最近若干筛选条件/层级，避免长时间运行后无限增长。</summary>
    private const int LayerCacheCapacity = 24;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly TestReportDataBuilder _builder = new();

    // 每层独立缓存。键 = 层级 + 查询条件/参数 + 数据库业务版本号（触发器在 testrecord 新增/更新/删除/补存后递增）。
    private readonly object _cacheGate = new();
    private readonly Dictionary<LayerCacheKey, object> _cache = new();
    private readonly Queue<LayerCacheKey> _cacheOrder = new();

    private enum QualityLayer
    {
        Summary,
        Overview,
        Trend,
        NgAnalysis,
        Capability,
        Comparison,
        DataHealth
    }

    public QualityStatisticsService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    /// <summary>
    /// 第一层：质量概览（总数/OK/NG/良率）。只做计数聚合，不加载明细，页面打开立即返回。
    /// </summary>
    public virtual Task<QualityOverview> GetQualityOverviewAsync(
        QualityQuery query,
        int shiftStartHour = DefaultShiftStartHour,
        int shiftLengthHours = DefaultShiftLengthHours,
        CancellationToken ct = default)
    {
        shiftStartHour = Math.Clamp(shiftStartHour, 0, 23);
        shiftLengthHours = Math.Clamp(shiftLengthHours, 1, 24);
        return Task.Run(async () =>
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
            var key = BuildCacheKey(
                QualityLayer.Overview, query, shiftStartHour, shiftLengthHours, DefaultIdleThresholdSeconds, version);
            if (GetCached<QualityOverview>(key) is { } cached) return cached;

            var range = BuildRangeQuery(db, query);
            var (total, ok) = await QueryTotalsAsync(range, ct);
            var overview = new QualityOverview(
                From: query.RangeStart,
                To: query.RangeEndExclusive.AddDays(-1),
                ModelName: string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
                LineNum: query.LineNum,
                GroupBy: query.GroupBy,
                Standard: string.IsNullOrWhiteSpace(query.Standard) ? null : query.Standard.Trim(),
                ShiftStartHour: shiftStartHour,
                ShiftLengthHours: shiftLengthHours,
                Total: total,
                Ok: ok,
                Ng: total - ok);
            StoreCached(key, overview);
            return overview;
        }, ct);
    }

    /// <summary>
    /// 第二层：按小时/班次/天/机型分桶与前后半段良率差。计数走 SQL GROUP BY，
    /// 趋势只投影 AddTime/TestValue 两列，不加载规格快照与大字段。
    /// </summary>
    public virtual Task<QualityTrendData> GetQualityTrendAsync(
        QualityQuery query,
        int shiftStartHour = DefaultShiftStartHour,
        int shiftLengthHours = DefaultShiftLengthHours,
        CancellationToken ct = default)
    {
        shiftStartHour = Math.Clamp(shiftStartHour, 0, 23);
        shiftLengthHours = Math.Clamp(shiftLengthHours, 1, 24);
        return Task.Run(async () =>
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
            var key = BuildCacheKey(
                QualityLayer.Trend, query, shiftStartHour, shiftLengthHours, DefaultIdleThresholdSeconds, version);
            if (GetCached<QualityTrendData>(key) is { } cached) return cached;

            var range = BuildRangeQuery(db, query);
            var (buckets, total, ok) = await BuildBucketsAsync(
                range, query.GroupBy, shiftStartHour, shiftLengthHours, ct);
            var trendRows = await range
                .OrderBy(x => x.AddTime)
                .Select(x => new TestRecord { AddTime = x.AddTime, TestValue = x.TestValue })
                .ToListAsync(ct);
            var data = new QualityTrendData(buckets, BuildTrend(trendRows), total, ok, total - ok);
            StoreCached(key, data);
            return data;
        }, ct);
    }

    /// <summary>
    /// 第三层：NG 原因 Pareto 与节拍。只加载 NG 明细（用于定位超差项）和节拍所需时间列，
    /// 不加载 OK 记录的规格快照/数值；节拍只投影 AddTime。
    /// </summary>
    public virtual Task<QualityNgAnalysis> GetNgAnalysisAsync(
        QualityQuery query,
        double idleThresholdSeconds = DefaultIdleThresholdSeconds,
        CancellationToken ct = default)
    {
        if (idleThresholdSeconds <= 0) idleThresholdSeconds = DefaultIdleThresholdSeconds;
        return Task.Run(async () =>
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
            var key = BuildCacheKey(
                QualityLayer.NgAnalysis, query, DefaultShiftStartHour, DefaultShiftLengthHours,
                idleThresholdSeconds, version);
            if (GetCached<QualityNgAnalysis>(key) is { } cached) return cached;

            var range = BuildRangeQuery(db, query);
            var ngRange = range.Where(x => x.TestValue == null || x.TestValue.ToLower() != OkValueLower);
            var ngDetails = await LoadDetailsAsync(ngRange, ct);
            var contexts = BuildContexts(ngDetails);
            var measured = new Dictionary<TestRecord, IReadOnlyList<MeasuredItem>>(ReferenceEqualityComparer.Instance);
            foreach (var context in contexts)
                measured[context.Record] = _builder.BuildMeasuredItems(context.Record, context.Snapshot);

            var (reasons, occurrences, withoutReason) = BuildNgReasons(contexts, measured);
            var timestamps = await range
                .OrderBy(x => x.AddTime)
                .Select(x => new TestRecord { AddTime = x.AddTime })
                .ToListAsync(ct);
            var analysis = new QualityNgAnalysis(
                reasons, occurrences, withoutReason, BuildTakt(timestamps, idleThresholdSeconds));
            StoreCached(key, analysis);
            return analysis;
        }, ct);
    }

    /// <summary>
    /// 第四层：过程能力（Cp/Cpk/Pp/Ppk）。仅在打开过程能力页或显式调用时计算。
    /// </summary>
    public virtual Task<IReadOnlyList<CapabilityRow>> GetCapabilityAsync(
        QualityQuery query,
        CancellationToken ct = default)
        => Task.Run(async () =>
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
            var key = BuildCacheKey(
                QualityLayer.Capability, query, DefaultShiftStartHour, DefaultShiftLengthHours,
                DefaultIdleThresholdSeconds, version);
            if (GetCached<CapabilityRow[]>(key) is { } cached) return (IReadOnlyList<CapabilityRow>)cached;

            var range = BuildRangeQuery(db, query);
            var details = await LoadDetailsAsync(range, ct);
            var contexts = BuildContexts(details);
            var rows = BuildCapability(contexts).ToArray();
            StoreCached(key, rows);
            return (IReadOnlyList<CapabilityRow>)rows;
        }, ct);

    /// <summary>
    /// 第五层：周期对比（上一等长区间 / 去年同期）。由用户主动查询，独立计算当前及对比周期。
    /// </summary>
    public virtual Task<QualityComparisonSummary> GetComparisonAsync(
        QualityQuery query,
        double idleThresholdSeconds = DefaultIdleThresholdSeconds,
        CancellationToken ct = default)
    {
        if (idleThresholdSeconds <= 0) idleThresholdSeconds = DefaultIdleThresholdSeconds;
        return Task.Run(async () =>
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
            var key = BuildCacheKey(
                QualityLayer.Comparison, query, DefaultShiftStartHour, DefaultShiftLengthHours,
                idleThresholdSeconds, version);
            if (GetCached<QualityComparisonSummary>(key) is { } cached) return cached;

            var range = BuildRangeQuery(db, query);
            var (total, ok) = await QueryTotalsAsync(range, ct);
            IReadOnlyList<CapabilityRow> capability = Array.Empty<CapabilityRow>();
            var takt = new TaktStats(0, 0, 0, 0, 0, 0, 0);
            if (total > 0)
            {
                var details = await LoadDetailsAsync(range, ct);
                var contexts = BuildContexts(details);
                capability = BuildCapability(contexts);
                takt = BuildTakt(details, idleThresholdSeconds);
            }
            var comparisons = await BuildComparisonsAsync(
                db, query, total, ok, capability, takt, idleThresholdSeconds, ct);
            StoreCached(key, comparisons);
            return comparisons;
        }, ct);
    }

    /// <summary>
    /// 数据健康度（追溯率、快照有效率、环境可用率、NG 定位率、能力样本充分度）。
    /// 只为健康分统计能力序列数量与样本数，不执行 Cp/Cpk 计算。
    /// </summary>
    public virtual Task<QualityDataHealth> GetDataHealthAsync(
        QualityQuery query,
        CancellationToken ct = default)
        => Task.Run(async () =>
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
            var key = BuildCacheKey(
                QualityLayer.DataHealth, query, DefaultShiftStartHour, DefaultShiftLengthHours,
                DefaultIdleThresholdSeconds, version);
            if (GetCached<QualityDataHealth>(key) is { } cached) return cached;

            var range = BuildRangeQuery(db, query);
            var details = await LoadDetailsAsync(range, ct);
            var contexts = BuildContexts(details);
            var measured = new Dictionary<TestRecord, IReadOnlyList<MeasuredItem>>(ReferenceEqualityComparer.Instance);
            foreach (var context in contexts)
            {
                if (!IsOk(context.Record))
                    measured[context.Record] = _builder.BuildMeasuredItems(context.Record, context.Snapshot);
            }
            var (_, _, withoutReason) = BuildNgReasons(contexts, measured);
            int series = CountCapabilitySeries(contexts, measured, out int sufficient);
            var health = BuildDataHealth(contexts, withoutReason, series, sufficient);
            StoreCached(key, health);
            return health;
        }, ct);

    public virtual async Task<QualitySummary> BuildAsync(
        QualityQuery query,
        int shiftStartHour = DefaultShiftStartHour,
        int shiftLengthHours = DefaultShiftLengthHours,
        double idleThresholdSeconds = DefaultIdleThresholdSeconds,
        CancellationToken ct = default)
    {
        shiftStartHour = Math.Clamp(shiftStartHour, 0, 23);
        shiftLengthHours = Math.Clamp(shiftLengthHours, 1, 24);
        if (idleThresholdSeconds <= 0) idleThresholdSeconds = DefaultIdleThresholdSeconds;

        await using var db = await _factory.CreateDbContextAsync(ct);
        long version = await DatabaseInitializer.GetBusinessVersionAsync(db, ct);
        var key = BuildCacheKey(
            QualityLayer.Summary, query, shiftStartHour, shiftLengthHours, idleThresholdSeconds, version);

        if (GetCached<QualitySummary>(key) is { } cached) return cached;

        var summary = await ComputeAsync(db, query, shiftStartHour, shiftLengthHours, idleThresholdSeconds, ct);
        StoreCached(key, summary);
        return summary;
    }

    /// <summary>区间内出现过的机型名，供筛选下拉使用。</summary>
    public async Task<List<string>> GetModelNamesAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.VacuumSettings.AsNoTracking()
            .OrderBy(x => x.ModelName)
            .Select(x => x.ModelName)
            .ToListAsync(ct);
    }

    // ── 缓存 ───────────────────────────────────────────────────────────────

    private static LayerCacheKey BuildCacheKey(
        QualityLayer layer,
        QualityQuery query,
        int shiftStartHour,
        int shiftLengthHours,
        double idleThresholdSeconds,
        long dataVersion)
        => new(
            layer,
            query.RangeStart,
            query.RangeEndExclusive,
            string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            query.LineNum,
            query.GroupBy,
            string.IsNullOrWhiteSpace(query.Standard) ? null : query.Standard.Trim(),
            shiftStartHour,
            shiftLengthHours,
            idleThresholdSeconds,
            dataVersion);

    private T? GetCached<T>(LayerCacheKey key) where T : class
    {
        lock (_cacheGate)
            return _cache.TryGetValue(key, out var cached) ? cached as T : null;
    }

    private void StoreCached(LayerCacheKey key, object value)
    {
        lock (_cacheGate)
        {
            if (!_cache.ContainsKey(key)) _cacheOrder.Enqueue(key);
            _cache[key] = value;
            while (_cache.Count > LayerCacheCapacity && _cacheOrder.Count > 0)
                _cache.Remove(_cacheOrder.Dequeue());
        }
    }

    // ── 主计算 ─────────────────────────────────────────────────────────────

    private async Task<QualitySummary> ComputeAsync(
        AppDbContext db,
        QualityQuery query,
        int shiftStartHour,
        int shiftLengthHours,
        double idleThresholdSeconds,
        CancellationToken ct)
    {
        var range = BuildFilteredRecordQuery(db, query)
            .Where(x => x.AddTime >= query.RangeStart && x.AddTime < query.RangeEndExclusive);

        // ① 计数与分桶全部交给 SQL GROUP BY：内存里只做「小时 → 天/班次」的桶键归并。
        var (buckets, total, ok) = await BuildBucketsAsync(
            range, query.GroupBy, shiftStartHour, shiftLengthHours, ct);

        // ② 明细只投影质量分析真正用到的列；空区间连明细都不拉。
        IReadOnlyList<TestRecord> details = total == 0
            ? Array.Empty<TestRecord>()
            : await LoadDetailsAsync(range, ct);

        // ③ 规格快照每条只解析一次：正式数据判定、数据健康、能力分组与测量项构建共用同一份。
        var contexts = BuildContexts(details);

        // ④ NG 记录的测量项只构建一次，NG 原因与过程能力共用，不再各自 BuildMeasuredItems 一遍。
        var measured = new Dictionary<TestRecord, IReadOnlyList<MeasuredItem>>(ReferenceEqualityComparer.Instance);
        foreach (var context in contexts)
        {
            if (!IsOk(context.Record))
                measured[context.Record] = _builder.BuildMeasuredItems(context.Record, context.Snapshot);
        }

        int ng = total - ok;
        var (reasons, occurrences, withoutReason) = BuildNgReasons(contexts, measured);
        var capability = BuildCapability(contexts, measured);
        var takt = BuildTakt(details, idleThresholdSeconds);
        int capabilitySeries = capability.Count;
        int sufficientSeries = capability.Count(x => x.EnoughSamples);
        var dataHealth = BuildDataHealth(contexts, withoutReason, capabilitySeries, sufficientSeries);
        var comparisons = await BuildComparisonsAsync(
            db,
            query,
            total,
            ok,
            capability,
            takt,
            idleThresholdSeconds,
            ct);

        return new QualitySummary(
            From: query.RangeStart,
            To: query.RangeEndExclusive.AddDays(-1),
            ModelName: string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            LineNum: query.LineNum,
            GroupBy: query.GroupBy,
            Total: total,
            Ok: ok,
            Ng: ng,
            NgOccurrences: occurrences,
            NgWithoutReason: withoutReason,
            TrendDeltaPoints: BuildTrend(details),
            ShiftStartHour: shiftStartHour,
            ShiftLengthHours: shiftLengthHours,
            Buckets: buckets,
            NgReasons: reasons,
            Capability: capability,
            Takt: takt)
        {
            DataHealth = dataHealth,
            Comparisons = comparisons,
            Standard = string.IsNullOrWhiteSpace(query.Standard) ? null : query.Standard.Trim()
        };
    }

    private static QualityDataHealth BuildDataHealth(
        IReadOnlyList<RecordContext> records,
        int unlocatedNgRecords,
        int capabilitySeries,
        int sufficientCapabilitySeries)
    {
        if (records.Count == 0) return QualityDataHealth.Empty;

        int traceable = 0;
        int validSnapshot = 0;
        int missingSnapshot = 0;
        int invalidSnapshot = 0;
        int usableEnvironment = 0;
        int ng = 0;

        foreach (var context in records)
        {
            var record = context.Record;
            var snapshot = context.Snapshot;
            if (QualityRecordData.HasTraceableSerialNumber(record))
                traceable++;
            if (!IsOk(record))
                ng++;

            if (snapshot != null)
                validSnapshot++;
            else if (string.IsNullOrWhiteSpace(record.SpecSnapshotJson))
                missingSnapshot++;
            else
                invalidSnapshot++;

            // snapshot 为 null 时 HasUsableEnvironment 必然返回 false（不会二次解析 JSON）。
            if (snapshot != null && QualityRecordData.HasUsableEnvironment(record, snapshot))
                usableEnvironment++;
        }

        return new QualityDataHealth(
            TotalRecords: records.Count,
            TraceableRecords: traceable,
            ValidSnapshotRecords: validSnapshot,
            MissingSnapshotRecords: missingSnapshot,
            InvalidSnapshotRecords: invalidSnapshot,
            UsableEnvironmentRecords: usableEnvironment,
            NgRecords: ng,
            LocatedNgRecords: Math.Max(0, ng - unlocatedNgRecords),
            CapabilitySeries: capabilitySeries,
            SufficientCapabilitySeries: sufficientCapabilitySeries);
    }

    private async Task<QualityComparisonSummary> BuildComparisonsAsync(
        AppDbContext db,
        QualityQuery query,
        int total,
        int ok,
        IReadOnlyList<CapabilityRow> currentCapability,
        TaktStats currentTakt,
        double idleThresholdSeconds,
        CancellationToken ct)
    {
        int rangeDays = (query.RangeEndExclusive - query.RangeStart).Days;
        var previousFrom = query.RangeStart.AddDays(-rangeDays);
        var previousToExclusive = query.RangeStart;
        var yearAgoFrom = query.RangeStart.AddYears(-1);
        var yearAgoToExclusive = query.RangeEndExclusive.AddYears(-1);

        var current = BuildPeriodMetrics(
            query.RangeStart,
            query.RangeEndExclusive.AddDays(-1),
            total,
            ok,
            currentCapability,
            currentTakt);
        var previous = await BuildComparisonPeriodAsync(
            db, query, previousFrom, previousToExclusive, idleThresholdSeconds, ct);
        var yearAgo = await BuildComparisonPeriodAsync(
            db, query, yearAgoFrom, yearAgoToExclusive, idleThresholdSeconds, ct);

        return new QualityComparisonSummary(current, previous, yearAgo);
    }

    /// <summary>
    /// 对比周期（上一等长区间 / 去年同期）：计数走 SQL 聚合，空周期直接返回；
    /// 只有非空周期才拉取节拍与 Cpk 需要的明细列。
    /// </summary>
    private async Task<QualityPeriodMetrics> BuildComparisonPeriodAsync(
        AppDbContext db,
        QualityQuery query,
        DateTime from,
        DateTime toExclusive,
        double idleThresholdSeconds,
        CancellationToken ct)
    {
        var range = BuildFilteredRecordQuery(db, query)
            .Where(x => x.AddTime >= from && x.AddTime < toExclusive);
        var (total, ok) = await QueryTotalsAsync(range, ct);
        if (total == 0)
            return QualityPeriodMetrics.Empty(from, toExclusive.AddDays(-1));

        var details = await LoadDetailsAsync(range, ct);
        var contexts = BuildContexts(details);

        var capability = BuildCapability(contexts);
        var takt = BuildTakt(details, idleThresholdSeconds);
        return BuildPeriodMetrics(from, toExclusive.AddDays(-1), total, ok, capability, takt);
    }

    private static QualityPeriodMetrics BuildPeriodMetrics(
        DateTime from,
        DateTime to,
        int total,
        int ok,
        IReadOnlyList<CapabilityRow> capability,
        TaktStats takt)
    {
        if (total == 0)
            return QualityPeriodMetrics.Empty(from, to);

        double? worstCpk = null;
        foreach (var row in capability)
        {
            double? index = row.Cpk ?? row.Ppk;
            if (!index.HasValue) continue;
            if (!worstCpk.HasValue || index.Value < worstCpk.Value)
                worstCpk = index.Value;
        }

        return new QualityPeriodMetrics(
            From: from,
            To: to,
            Total: total,
            Ok: ok,
            Ng: total - ok,
            WorstCpk: worstCpk,
            AverageTaktSeconds: takt.SampleCount > 0 ? takt.AverageSeconds : null,
            CapabilitySeries: capability.Count);
    }

    // ── SQL 聚合：计数与分桶 ──────────────────────────────────────────────

    private static async Task<(int Total, int Ok)> QueryTotalsAsync(
        IQueryable<TestRecord> range,
        CancellationToken ct)
    {
        int total = await range.CountAsync(ct);
        if (total == 0) return (0, 0);
        int ok = await range.CountAsync(
            x => x.TestValue != null && x.TestValue.ToLower() == OkValueLower, ct);
        return (total, ok);
    }

    /// <summary>
    /// 计数与分桶下推 SQL GROUP BY：时间维度按小时分组（三种时间桶的最小粒度），
    /// 天桶 / 班次桶在内存里把小时归并即可；机型维度直接按 ModelName 分组。
    /// 回传行数最多是「有数据的小时数 / 机型数」，不再是区间内的记录条数。
    /// </summary>
    private static async Task<(List<QualityBucket> Buckets, int Total, int Ok)> BuildBucketsAsync(
        IQueryable<TestRecord> range,
        QualityGroupBy groupBy,
        int shiftStartHour,
        int shiftLengthHours,
        CancellationToken ct)
    {
        if (groupBy == QualityGroupBy.Model)
        {
            var rows = await range
                .GroupBy(x => x.ModelName)
                .Select(g => new
                {
                    ModelName = g.Key,
                    Total = g.Count(),
                    Ok = g.Sum(x => x.TestValue != null && x.TestValue.ToLower() == OkValueLower ? 1 : 0),
                    FirstTime = g.Min(x => x.AddTime),
                    LastTime = g.Max(x => x.AddTime)
                })
                .ToListAsync(ct);

            // 机型名按忽略大小写归并（与原先内存 GroupBy 口径一致），组键取首次出现的那条记录。
            var merged = new Dictionary<string, (string Key, DateTime First, DateTime Last, int Total, int Ok)>(
                StringComparer.OrdinalIgnoreCase);
            int total = 0, ok = 0;
            foreach (var row in rows.OrderBy(x => x.FirstTime))
            {
                string name = row.ModelName ?? string.Empty;
                total += row.Total;
                ok += row.Ok;

                if (!merged.TryGetValue(name, out var acc))
                    acc = (name, row.FirstTime, row.LastTime, 0, 0);
                if (row.FirstTime < acc.First) acc.First = row.FirstTime;
                if (row.LastTime > acc.Last) acc.Last = row.LastTime;
                acc.Total += row.Total;
                acc.Ok += row.Ok;
                merged[name] = acc;
            }

            var modelBuckets = merged.Values
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .Select(x => new QualityBucket(
                    Key: x.Key,
                    Label: string.IsNullOrWhiteSpace(x.Key) ? "—" : x.Key,
                    Start: x.First,
                    End: x.Last.AddSeconds(1),
                    Total: x.Total,
                    Ok: x.Ok,
                    Ng: x.Total - x.Ok))
                .ToList();
            return (modelBuckets, total, ok);
        }

        var hourly = await range
            .GroupBy(x => new { x.AddTime.Year, x.AddTime.Month, x.AddTime.Day, x.AddTime.Hour })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Total = g.Count(),
                Ok = g.Sum(x => x.TestValue != null && x.TestValue.ToLower() == OkValueLower ? 1 : 0)
            })
            .ToListAsync(ct);

        int totalAll = 0, okAll = 0;
        var bucketsByStart = new SortedDictionary<DateTime, (string Label, DateTime End, int Total, int Ok, int Ng)>();
        foreach (var row in hourly)
        {
            totalAll += row.Total;
            okAll += row.Ok;

            // 班次边界都落在整点（班次起点与长度均为整小时），同一小时内的记录必属同一桶。
            var hourStart = new DateTime(row.Year, row.Month, row.Day, row.Hour, 0, 0);
            var (start, end, label) = BucketOf(hourStart, groupBy, shiftStartHour, shiftLengthHours);
            if (!bucketsByStart.TryGetValue(start, out var current)) current = (label, end, 0, 0, 0);

            current.Total += row.Total;
            current.Ok += row.Ok;
            current.Ng += row.Total - row.Ok;
            bucketsByStart[start] = current;
        }

        var buckets = new List<QualityBucket>(bucketsByStart.Count);
        foreach (var (start, value) in bucketsByStart)
        {
            buckets.Add(new QualityBucket(
                Key: start.ToString("yyyyMMddHHmm"),
                Label: value.Label,
                Start: start,
                End: value.End,
                Total: value.Total,
                Ok: value.Ok,
                Ng: value.Ng));
        }

        return (buckets, totalAll, okAll);
    }

    private static (DateTime Start, DateTime End, string Label) BucketOf(
        DateTime time,
        QualityGroupBy groupBy,
        int shiftStartHour,
        int shiftLengthHours)
    {
        switch (groupBy)
        {
            case QualityGroupBy.Hour:
            {
                var start = new DateTime(time.Year, time.Month, time.Day, time.Hour, 0, 0);
                return (start, start.AddHours(1), start.ToString("MM-dd HH:00"));
            }

            case QualityGroupBy.Shift:
            {
                // 一天可能不止一个班次：先对齐到当天（或前一天）的班次起点，
                // 再按班次长度向前取整，否则 07:30 会被错误地归到前一天的白班。
                var anchor = time.Date.AddHours(shiftStartHour);
                if (time < anchor) anchor = anchor.AddDays(-1);

                int steps = (int)Math.Floor((time - anchor).TotalHours / shiftLengthHours);
                var start = anchor.AddHours(steps * shiftLengthHours);
                var end = start.AddHours(shiftLengthHours);
                return (start, end, $"{start:MM-dd HH:mm} → {end:MM-dd HH:mm}");
            }

            default:
            {
                var start = time.Date;
                return (start, start.AddDays(1), start.ToString("MM-dd"));
            }
        }
    }

    // ── 明细投影 ───────────────────────────────────────────────────────────

    /// <summary>
    /// 拉取明细行，但只投影质量分析用到的列：数值列供 BuildMeasuredItems 还原测量项，
    /// 快照 JSON 供能力分组 / NG 定位 / 数据健康，其余（采样点、报告、操作员、环境等）一律不查。
    /// </summary>
    private static Task<List<TestRecord>> LoadDetailsAsync(IQueryable<TestRecord> range, CancellationToken ct)
        => range
            .OrderBy(x => x.AddTime)
            .Select(x => new TestRecord
            {
                RecId = x.RecId,
                Sn = x.Sn,
                ModelName = x.ModelName,
                AddTime = x.AddTime,
                TestValue = x.TestValue,
                TestVerdict = x.TestVerdict,
                VerdictReasonCode = x.VerdictReasonCode,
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
            })
            .ToListAsync(ct);

    /// <summary>
    /// 解析每条记录的规格快照。同一配方版本冻结出的快照 JSON 文本完全相同，
    /// 按文本缓存解析结果，避免几千条记录把同一份 1KB+ JSON 反序列化几千遍。
    /// </summary>
    private static List<RecordContext> BuildContexts(IReadOnlyList<TestRecord> records)
    {
        var contexts = new List<RecordContext>(records.Count);
        var snapshots = new Dictionary<string, SpecSnapshot?>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            string key = record.SpecSnapshotJson ?? string.Empty;
            if (!snapshots.TryGetValue(key, out var snapshot))
            {
                snapshot = SpecSnapshot.TryParse(key);
                snapshots[key] = snapshot;
            }
            contexts.Add(new RecordContext(record, snapshot));
        }
        return contexts;
    }

    // ── NG 原因 Pareto ─────────────────────────────────────────────────────

    private static (List<NgReasonItem> Items, int Occurrences, int WithoutReason) BuildNgReasons(
        IReadOnlyList<RecordContext> records,
        IReadOnlyDictionary<TestRecord, IReadOnlyList<MeasuredItem>> measured)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int occurrences = 0;
        int withoutReason = 0;

        foreach (var context in records)
        {
            if (IsOk(context.Record)) continue;

            var items = measured[context.Record];
            var failed = items
                .Where(x => x.Status == JudgementStatus.Ng)
                .Select(x => x.Key)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (failed.Count == 0)
            {
                // NG 但定位不到超差项：记录缺少有效规格快照
                withoutReason++;
                counts[QualityStatisticsKeys.UnknownReason] =
                    counts.GetValueOrDefault(QualityStatisticsKeys.UnknownReason) + 1;
                occurrences++;
                continue;
            }

            foreach (var key in failed)
            {
                counts[key] = counts.GetValueOrDefault(key) + 1;
                occurrences++;
            }
        }

        var ordered = counts
            .OrderByDescending(x => x.Value)
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .ToList();

        var result = new List<NgReasonItem>(ordered.Count);
        int running = 0;
        foreach (var (key, count) in ordered)
        {
            running += count;
            result.Add(new NgReasonItem(
                Key: key,
                Count: count,
                Percent: occurrences > 0 ? Math.Round(count * 100.0 / occurrences, 1) : 0,
                CumulativePercent: occurrences > 0 ? Math.Round(running * 100.0 / occurrences, 1) : 0));
        }

        return (result, occurrences, withoutReason);
    }

    // ── 过程能力 ───────────────────────────────────────────────────────────

    private List<CapabilityRow> BuildCapability(
        IReadOnlyList<RecordContext> records,
        IReadOnlyDictionary<TestRecord, IReadOnlyList<MeasuredItem>>? measured = null)
    {
        var rows = new List<CapabilityRow>();

        // 正式过程能力只使用正式过程数据：模拟/演示数据（Mock/Simulation、SIM-/DEMO- 前缀）、
        // 设备异常（EquipmentError）与无效/未完成测量不得混入 Cpk/Ppk。
        foreach (var group in records
                     .Where(x => QualityRecordData.ClassifyProcessData(x.Record, x.Snapshot)
                                 == QualityFormalExclusion.None)
                     .GroupBy(x => x.Record.ModelName, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderBy(x => x.Record.AddTime).ToList();

            // 同机型可能在同一统计区间内改过限值：按每条记录自己的规格快照分组，
            // 每组用该组的限值单独算 Cpk/Ppk，不能用最新一套规格解释全部历史数据。
            var snapshotGroups = ordered
                .Where(x => x.Snapshot != null)
                .GroupBy(x => SnapshotKey(x.Snapshot!))
                .OrderBy(g => g.Min(x => x.Record.AddTime))
                .ToList();

            foreach (var version in snapshotGroups)
            {
                var versionRecords = version.OrderBy(x => x.Record.AddTime).ToList();
                var snapshot = version.First().Snapshot!;
                AppendCapabilityRows(
                    rows,
                    group.Key,
                    versionRecords,
                    snapshot,
                    measured,
                    specFrom: versionRecords[0].Record.AddTime);
            }
        }

        return rows;
    }

    private void AppendCapabilityRows(
        List<CapabilityRow> rows,
        string modelName,
        IReadOnlyList<RecordContext> records,
        SpecSnapshot snapshot,
        IReadOnlyDictionary<TestRecord, IReadOnlyList<MeasuredItem>>? measured,
        DateTime? specFrom)
    {
        var values = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var context in records)
        {
            // NG 记录的测量项已在 NG 原因里构建过，直接复用；其余记录在这里构建一次。
            var items = measured != null && measured.TryGetValue(context.Record, out var cached)
                ? cached
                : _builder.BuildMeasuredItems(context.Record, context.Snapshot);
            foreach (var item in items)
            {
                if (!values.TryGetValue(item.Key, out var list))
                {
                    list = new List<double>();
                    values[item.Key] = list;
                }
                list.Add(item.Value);
            }
        }

        foreach (var key in QualityStatisticsKeys.ItemOrder)
        {
            if (!values.TryGetValue(key, out var list) || list.Count < 2) continue;
            if (!TryGetLimits(key, snapshot, out double lsl, out double usl)) continue;

            string unit = key switch
            {
                QualityStatisticsKeys.ItemFlow => snapshot.FlowUnit,
                QualityStatisticsKeys.ItemPower or QualityStatisticsKeys.ItemP2 => "W",
                QualityStatisticsKeys.ItemCurrent => "A",
                QualityStatisticsKeys.ItemEfficiency => "%",
                QualityStatisticsKeys.ItemVacuum => TestStandardCatalog.VacuumUnitLabel(
                    TestStandardCatalog.Parse(snapshot.Standard)),
                _ => string.Empty
            };
            rows.Add(ComputeCapability(
                modelName,
                key,
                list,
                lsl,
                usl,
                specFrom,
                unit,
                SnapshotKey(snapshot)));
        }
    }

    /// <summary>规格版本键：只取影响判定的限值组合、启用步骤与算法口径，避免 JSON 字段顺序造成同版本被拆开。</summary>
    internal static string SnapshotKey(SpecSnapshot snapshot)
        => string.Join('|',
            snapshot.Steps,
            // 执行顺序不同 = 测量时的热机/气路状态不同，整列数值会系统性平移；
            // 不单独成组的话，两种流程的数据会混进同一个 Cpk，σ 被抬高。
            snapshot.StepOrderKey,
            snapshot.QLo.ToString("R", CultureInfo.InvariantCulture),
            snapshot.QHi.ToString("R", CultureInfo.InvariantCulture),
            snapshot.OpenPowerLo.ToString("R", CultureInfo.InvariantCulture),
            snapshot.OpenPowerHi.ToString("R", CultureInfo.InvariantCulture),
            snapshot.OpenCurrentLo.ToString("R", CultureInfo.InvariantCulture),
            snapshot.OpenCurrentHi.ToString("R", CultureInfo.InvariantCulture),
            snapshot.P2Lo.ToString("R", CultureInfo.InvariantCulture),
            snapshot.P2Hi.ToString("R", CultureInfo.InvariantCulture),
            snapshot.EtaLo.ToString("R", CultureInfo.InvariantCulture),
            snapshot.EtaHi.ToString("R", CultureInfo.InvariantCulture),
            snapshot.VacuumLo.ToString("R", CultureInfo.InvariantCulture),
            snapshot.VacuumHi.ToString("R", CultureInfo.InvariantCulture),
            // 口径（真空 ÷3 / DC 阈值与倍率）不同 = 测量值不可比，必须单独成组；
            // 否则 /3 与 max 两组数据会被算进同一个 Cpk，σ 直接失真。
            snapshot.AlgorithmCaliberKey,
            // 适用标准与风量单位（CFM vs L/s）不同 = 量级与判定口径都不同，不能混进同一组
            snapshot.StandardKey,
            snapshot.FlowUnitKey);

    private static CapabilityRow ComputeCapability(
        string modelName,
        string itemKey,
        IReadOnlyList<double> values,
        double lsl,
        double usl,
        DateTime? specFrom,
        string unit,
        string specVersionKey)
    {
        int n = values.Count;
        double mean = values.Average();

        double sumSq = 0;
        for (int i = 0; i < n; i++) sumSq += (values[i] - mean) * (values[i] - mean);
        double stdOverall = n > 1 ? Math.Sqrt(sumSq / (n - 1)) : 0;

        double mrSum = 0;
        int mrCount = 0;
        for (int i = 1; i < n; i++)
        {
            mrSum += Math.Abs(values[i] - values[i - 1]);
            mrCount++;
        }
        double sigmaWithin = mrCount > 0 ? (mrSum / mrCount) / MovingRangeConstant : 0;

        double width = usl - lsl;
        double margin = Math.Min(usl - mean, mean - lsl);

        double? cp = null, cpk = null, pp = null, ppk = null;
        if (sigmaWithin > 1e-9)
        {
            cp = Math.Round(width / (6 * sigmaWithin), 3);
            cpk = Math.Round(margin / (3 * sigmaWithin), 3);
        }
        if (stdOverall > 1e-9)
        {
            pp = Math.Round(width / (6 * stdOverall), 3);
            ppk = Math.Round(margin / (3 * stdOverall), 3);
        }

        return new CapabilityRow(
            ModelName: modelName,
            ItemKey: itemKey,
            Count: n,
            Mean: Math.Round(mean, 4),
            StdDevOverall: Math.Round(stdOverall, 4),
            SigmaWithin: Math.Round(sigmaWithin, 4),
            Lsl: lsl,
            Usl: usl,
            Cp: cp,
            Cpk: cpk,
            Pp: pp,
            Ppk: ppk,
            EnoughSamples: n >= RecommendedCapabilitySamples,
            Unit: unit,
            SpecFrom: specFrom,
            SpecVersionKey: specVersionKey);
    }

    private static bool TryGetLimits(
        string itemKey,
        SpecSnapshot snapshot,
        out double lsl,
        out double usl)
    {
        (lsl, usl) = itemKey switch
        {
            QualityStatisticsKeys.ItemFlow => (snapshot.QLo, snapshot.QHi),
            QualityStatisticsKeys.ItemPower => (snapshot.OpenPowerLo, snapshot.OpenPowerHi),
            QualityStatisticsKeys.ItemCurrent => (snapshot.OpenCurrentLo, snapshot.OpenCurrentHi),
            QualityStatisticsKeys.ItemP2 => (snapshot.P2Lo, snapshot.P2Hi),
            QualityStatisticsKeys.ItemEfficiency => (snapshot.EtaLo, snapshot.EtaHi),
            QualityStatisticsKeys.ItemVacuum => (snapshot.VacuumLo, snapshot.VacuumHi),
            _ => (0, 0)
        };

        return true;
    }

    // ── 节拍 ───────────────────────────────────────────────────────────────

    private static TaktStats BuildTakt(IReadOnlyList<TestRecord> records, double idleThresholdSeconds)
    {
        if (records.Count < 2) return new TaktStats(0, 0, 0, 0, 0, 0, 0);

        var active = new List<double>(records.Count);
        int idleCount = 0;
        double idleSeconds = 0;

        for (int i = 1; i < records.Count; i++)
        {
            double delta = (records[i].AddTime - records[i - 1].AddTime).TotalSeconds;
            if (delta < 0) continue;

            if (delta > idleThresholdSeconds)
            {
                idleCount++;
                idleSeconds += delta;
                continue;
            }

            active.Add(delta);
        }

        if (active.Count == 0)
            return new TaktStats(0, 0, 0, 0, idleCount, Math.Round(idleSeconds, 1), 0);

        double average = active.Average();
        return new TaktStats(
            SampleCount: active.Count,
            AverageSeconds: Math.Round(average, 1),
            MedianSeconds: Math.Round(PercentileInterpolated(active, 0.5), 1),
            P95Seconds: Math.Round(PercentileInterpolated(active, 0.95), 1),
            IdleCount: idleCount,
            IdleSeconds: Math.Round(idleSeconds, 1),
            UnitsPerHour: average > 0 ? Math.Round(3600.0 / average, 1) : 0);
    }

    // ── 趋势：后半段良率 − 前半段良率（百分点）────────────────────────────

    private static double BuildTrend(IReadOnlyList<TestRecord> records)
    {
        if (records.Count < 2) return 0;

        var start = records[0].AddTime;
        var end = records[^1].AddTime;
        if (end <= start) return 0;

        var middle = start + TimeSpan.FromTicks((end - start).Ticks / 2);

        int firstTotal = 0, firstOk = 0, secondTotal = 0, secondOk = 0;
        foreach (var record in records)
        {
            if (record.AddTime < middle)
            {
                firstTotal++;
                if (IsOk(record)) firstOk++;
            }
            else
            {
                secondTotal++;
                if (IsOk(record)) secondOk++;
            }
        }

        if (firstTotal == 0 || secondTotal == 0) return 0;

        double firstYield = firstOk * 100.0 / firstTotal;
        double secondYield = secondOk * 100.0 / secondTotal;
        return Math.Round(secondYield - firstYield, 1);
    }

    private static IQueryable<TestRecord> BuildFilteredRecordQuery(
        AppDbContext db,
        QualityQuery query)
        // 时间范围由调用方追加：同一份查询既要出明细也要出计数，重复构造会多扫一遍表
        => FilterRecords(db.TestRecords.AsNoTracking(), query);

    private static IQueryable<TestRecord> BuildRangeQuery(AppDbContext db, QualityQuery query)
        => BuildFilteredRecordQuery(db, query)
            .Where(x => x.AddTime >= query.RangeStart && x.AddTime < query.RangeEndExclusive);

    /// <summary>
    /// 只统计能力序列数量/样本充分度，不计算均值、移动极差与 Cp/Cpk。
    /// 分组口径与 <see cref="BuildCapability"/> 完全一致（正式数据、机型、规格版本、受监控测量项）。
    /// </summary>
    private int CountCapabilitySeries(
        IReadOnlyList<RecordContext> records,
        IReadOnlyDictionary<TestRecord, IReadOnlyList<MeasuredItem>> measured,
        out int sufficient)
    {
        int series = 0;
        sufficient = 0;
        foreach (var group in records
                     .Where(x => QualityRecordData.ClassifyProcessData(x.Record, x.Snapshot)
                                 == QualityFormalExclusion.None)
                     .GroupBy(x => x.Record.ModelName, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderBy(x => x.Record.AddTime);
            foreach (var version in ordered
                         .Where(x => x.Snapshot != null)
                         .GroupBy(x => SnapshotKey(x.Snapshot!)))
            {
                var snapshot = version.First().Snapshot!;
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var context in version.OrderBy(x => x.Record.AddTime))
                {
                    var items = measured.TryGetValue(context.Record, out var cached)
                        ? cached
                        : _builder.BuildMeasuredItems(context.Record, context.Snapshot);
                    foreach (var item in items)
                        counts[item.Key] = counts.GetValueOrDefault(item.Key) + 1;
                }

                foreach (var key in QualityStatisticsKeys.ItemOrder)
                {
                    if (!counts.TryGetValue(key, out int count) || count < 2) continue;
                    if (!TryGetLimits(key, snapshot, out _, out _)) continue;
                    series++;
                    if (count >= RecommendedCapabilitySamples) sufficient++;
                }
            }
        }
        return series;
    }

    /// <summary>一条记录 + 只解析一次的规格快照：健康度、能力、NG 原因与正式数据判定共用。</summary>
    private sealed record RecordContext(TestRecord Record, SpecSnapshot? Snapshot);

    /// <summary>分层结果缓存键：层级 + 查询条件（含班次/停线参数）+ 数据库业务版本号。</summary>
    private readonly record struct LayerCacheKey(
        QualityLayer Layer,
        DateTime RangeStart,
        DateTime RangeEndExclusive,
        string? ModelName,
        int? LineNum,
        QualityGroupBy GroupBy,
        string? Standard,
        int ShiftStartHour,
        int ShiftLengthHours,
        double IdleThresholdSeconds,
        long DataVersion);
}
