using Microsoft.EntityFrameworkCore;
using System.Globalization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 质量统计：产量/良率分组、NG 原因 Pareto、过程能力（Cp/Cpk/Pp/Ppk）与节拍。
///
/// 口径说明（界面上也会标注，避免现场误读）：
/// · 良率 = OK 台数 / 总台数；判定直接取记录里的 TestValue，不重算。
/// · NG 原因按「超差项」统计：一台机器多项超差计多次，因此 Pareto 各项占比之和为 100%。
///   旧记录既没有规格快照、当前机型也已被删除时无法定位超差项，归入 Unknown。
/// · 过程能力的限值取该机型区间内最新一条带快照记录的规格；都没有快照时回退当前机型设置。
///   Cpk 用移动极差估计组内标准差，Ppk 用整体标准差。
/// · 节拍只统计相邻两台的正常间隔，超过阈值（默认 10 分钟）视为停线单独计，不拉低平均节拍。
/// </summary>
public sealed class QualityStatisticsService
{
    public const int DefaultShiftStartHour = 8;
    public const int DefaultShiftLengthHours = 12;
    public const int RecommendedCapabilitySamples = 30;
    public const double DefaultIdleThresholdSeconds = 600;

    /// <summary>移动极差法常数：MRbar / d2，d2(2) = 1.128。</summary>
    private const double MovingRangeConstant = 1.128;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly TestReportDataBuilder _builder = new();

    public QualityStatisticsService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<QualitySummary> BuildAsync(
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

        var records = await BuildFilteredRecordQuery(db, query)
            .Where(x => x.AddTime >= query.RangeStart && x.AddTime < query.RangeEndExclusive)
            .OrderBy(x => x.AddTime)
            .ToListAsync(ct);

        var models = await db.VacuumSettings.AsNoTracking().ToListAsync(ct);
        var modelByName = models
            .GroupBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int ok = CountOk(records);
        int ng = records.Count - ok;

        var buckets = BuildBuckets(records, query.GroupBy, shiftStartHour, shiftLengthHours);
        var (reasons, occurrences, withoutReason) = BuildNgReasons(records, modelByName);
        var capability = BuildCapability(records, modelByName);
        var takt = BuildTakt(records, idleThresholdSeconds);
        var dataHealth = BuildDataHealth(records, withoutReason, capability);
        var comparisons = await BuildComparisonsAsync(
            db,
            query,
            records,
            modelByName,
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
            Total: records.Count,
            Ok: ok,
            Ng: ng,
            NgOccurrences: occurrences,
            NgWithoutReason: withoutReason,
            TrendDeltaPoints: BuildTrend(records),
            ShiftStartHour: shiftStartHour,
            ShiftLengthHours: shiftLengthHours,
            Buckets: buckets,
            NgReasons: reasons,
            Capability: capability,
            Takt: takt)
        {
            DataHealth = dataHealth,
            Comparisons = comparisons
        };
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

    private static bool IsOk(TestRecord record)
        => string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase);

    /// <summary>用显式循环而不是 LINQ Count：IReadOnlyList 自带 Count 属性，扩展方法容易产生歧义。</summary>
    private static int CountOk(IEnumerable<TestRecord> records)
    {
        int count = 0;
        foreach (var record in records)
        {
            if (IsOk(record)) count++;
        }
        return count;
    }

    private static QualityDataHealth BuildDataHealth(
        IReadOnlyList<TestRecord> records,
        int unlocatedNgRecords,
        IReadOnlyList<CapabilityRow> capability)
    {
        if (records.Count == 0) return QualityDataHealth.Empty;

        int traceable = 0;
        int validSnapshot = 0;
        int missingSnapshot = 0;
        int invalidSnapshot = 0;
        int usableEnvironment = 0;
        int ng = 0;

        foreach (var record in records)
        {
            if (QualityRecordData.HasTraceableSerialNumber(record))
                traceable++;
            if (!IsOk(record))
                ng++;

            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            if (snapshot != null)
                validSnapshot++;
            else if (string.IsNullOrWhiteSpace(record.SpecSnapshotJson))
                missingSnapshot++;
            else
                invalidSnapshot++;

            if (QualityRecordData.HasUsableEnvironment(record, snapshot))
                usableEnvironment++;
        }

        int sufficient = capability.Count(x => x.EnoughSamples);
        return new QualityDataHealth(
            TotalRecords: records.Count,
            TraceableRecords: traceable,
            ValidSnapshotRecords: validSnapshot,
            MissingSnapshotRecords: missingSnapshot,
            InvalidSnapshotRecords: invalidSnapshot,
            UsableEnvironmentRecords: usableEnvironment,
            NgRecords: ng,
            LocatedNgRecords: Math.Max(0, ng - unlocatedNgRecords),
            CapabilitySeries: capability.Count,
            SufficientCapabilitySeries: sufficient);
    }

    private async Task<QualityComparisonSummary> BuildComparisonsAsync(
        AppDbContext db,
        QualityQuery query,
        IReadOnlyList<TestRecord> currentRecords,
        IReadOnlyDictionary<string, VacuumModelSetting> modelByName,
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

        var comparisonRecords = await BuildFilteredRecordQuery(db, query)
            .Where(x =>
                (x.AddTime >= previousFrom && x.AddTime < previousToExclusive)
                || (x.AddTime >= yearAgoFrom && x.AddTime < yearAgoToExclusive))
            .OrderBy(x => x.AddTime)
            .ToListAsync(ct);

        var previousRecords = comparisonRecords
            .Where(x => x.AddTime >= previousFrom && x.AddTime < previousToExclusive)
            .ToList();
        var yearAgoRecords = comparisonRecords
            .Where(x => x.AddTime >= yearAgoFrom && x.AddTime < yearAgoToExclusive)
            .ToList();

        var current = BuildPeriodMetrics(
            query.RangeStart,
            query.RangeEndExclusive.AddDays(-1),
            currentRecords,
            currentCapability,
            currentTakt);
        var previous = BuildComparisonPeriod(
            previousFrom,
            previousToExclusive,
            previousRecords,
            modelByName,
            idleThresholdSeconds);
        var yearAgo = BuildComparisonPeriod(
            yearAgoFrom,
            yearAgoToExclusive,
            yearAgoRecords,
            modelByName,
            idleThresholdSeconds);

        return new QualityComparisonSummary(current, previous, yearAgo);
    }

    private QualityPeriodMetrics BuildComparisonPeriod(
        DateTime from,
        DateTime toExclusive,
        IReadOnlyList<TestRecord> records,
        IReadOnlyDictionary<string, VacuumModelSetting> modelByName,
        double idleThresholdSeconds)
    {
        var capability = BuildCapability(records, modelByName);
        var takt = BuildTakt(records, idleThresholdSeconds);
        return BuildPeriodMetrics(
            from,
            toExclusive.AddDays(-1),
            records,
            capability,
            takt);
    }

    private static QualityPeriodMetrics BuildPeriodMetrics(
        DateTime from,
        DateTime to,
        IReadOnlyList<TestRecord> records,
        IReadOnlyList<CapabilityRow> capability,
        TaktStats takt)
    {
        if (records.Count == 0)
            return QualityPeriodMetrics.Empty(from, to);

        int ok = CountOk(records);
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
            Total: records.Count,
            Ok: ok,
            Ng: records.Count - ok,
            WorstCpk: worstCpk,
            AverageTaktSeconds: takt.SampleCount > 0 ? takt.AverageSeconds : null,
            CapabilitySeries: capability.Count);
    }

    // ── 分组桶 ────────────────────────────────────────────────────────────

    private static List<QualityBucket> BuildBuckets(
        IReadOnlyList<TestRecord> records,
        QualityGroupBy groupBy,
        int shiftStartHour,
        int shiftLengthHours)
    {
        var list = new List<QualityBucket>();
        if (records.Count == 0) return list;

        if (groupBy == QualityGroupBy.Model)
        {
            foreach (var group in records
                .GroupBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var ordered = group.OrderBy(x => x.AddTime).ToList();
                int okCount = CountOk(ordered);
                list.Add(new QualityBucket(
                    Key: group.Key,
                    Label: string.IsNullOrWhiteSpace(group.Key) ? "—" : group.Key,
                    Start: ordered[0].AddTime,
                    End: ordered[^1].AddTime.AddSeconds(1),
                    Total: ordered.Count,
                    Ok: okCount,
                    Ng: ordered.Count - okCount));
            }
            return list;
        }

        var acc = new SortedDictionary<DateTime, (string Label, DateTime End, int Total, int Ok, int Ng)>();
        foreach (var record in records)
        {
            var (start, end, label) = BucketOf(record.AddTime, groupBy, shiftStartHour, shiftLengthHours);
            if (!acc.TryGetValue(start, out var current)) current = (label, end, 0, 0, 0);

            current.Total++;
            if (IsOk(record)) current.Ok++;
            else current.Ng++;

            acc[start] = current;
        }

        foreach (var (start, value) in acc)
        {
            list.Add(new QualityBucket(
                Key: start.ToString("yyyyMMddHHmm"),
                Label: value.Label,
                Start: start,
                End: value.End,
                Total: value.Total,
                Ok: value.Ok,
                Ng: value.Ng));
        }

        return list;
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

    // ── NG 原因 Pareto ─────────────────────────────────────────────────────

    private (List<NgReasonItem> Items, int Occurrences, int WithoutReason) BuildNgReasons(
        IReadOnlyList<TestRecord> records,
        IReadOnlyDictionary<string, VacuumModelSetting> modelByName)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int occurrences = 0;
        int withoutReason = 0;

        foreach (var record in records)
        {
            if (IsOk(record)) continue;

            var items = _builder.BuildMeasuredItems(record, FindModel(modelByName, record.ModelName));
            var failed = items
                .Where(x => x.Status == JudgementStatus.Ng)
                .Select(x => x.Key)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (failed.Count == 0)
            {
                // NG 但定位不到超差项：既没有快照，当前机型也已被删/改名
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
        IReadOnlyList<TestRecord> records,
        IReadOnlyDictionary<string, VacuumModelSetting> modelByName)
    {
        var rows = new List<CapabilityRow>();

        foreach (var group in records.GroupBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
                                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderBy(x => x.AddTime).ToList();
            var fallback = FindModel(modelByName, group.Key);

            // 同机型可能在同一统计区间内改过限值：按每条记录自己的规格快照分组，
            // 每组用该组的限值单独算 Cpk/Ppk，不能用最新一套规格解释全部历史数据。
            var snapshotGroups = ordered
                .Select(record => new { Record = record, Snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson) })
                .Where(x => x.Snapshot != null)
                .GroupBy(x => SnapshotKey(x.Snapshot!))
                .OrderBy(g => g.Min(x => x.Record.AddTime))
                .ToList();

            foreach (var version in snapshotGroups)
            {
                var versionRecords = version.Select(x => x.Record).OrderBy(x => x.AddTime).ToList();
                var snapshot = version.First().Snapshot!;
                AppendCapabilityRows(
                    rows, group.Key, versionRecords, snapshot, fallback, limitsFromSnapshot: true,
                    specFrom: versionRecords[0].AddTime);
            }

            // 没有快照的旧记录无法还原当时限值，单独成组并明确标记，不能混进任一快照版本。
            var legacy = ordered
                .Where(x => SpecSnapshot.TryParse(x.SpecSnapshotJson) == null)
                .ToList();
            if (legacy.Count > 0 && fallback != null)
            {
                AppendCapabilityRows(
                    rows, group.Key, legacy, snapshot: null, fallback, limitsFromSnapshot: false,
                    specFrom: null);
            }
        }

        return rows;
    }

    private void AppendCapabilityRows(
        List<CapabilityRow> rows,
        string modelName,
        IReadOnlyList<TestRecord> records,
        SpecSnapshot? snapshot,
        VacuumModelSetting? fallback,
        bool limitsFromSnapshot,
        DateTime? specFrom)
    {
        var values = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            foreach (var item in _builder.BuildMeasuredItems(record, fallback))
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
            if (!TryGetLimits(key, snapshot, fallback, out double lsl, out double usl)) continue;

            string unit = key switch
            {
                QualityStatisticsKeys.ItemFlow => (fallback?.UnitIsLiterPerSec ?? true) ? "L/s" : "m³/min",
                QualityStatisticsKeys.ItemPower or QualityStatisticsKeys.ItemP2 => "W",
                QualityStatisticsKeys.ItemCurrent => "A",
                QualityStatisticsKeys.ItemEfficiency => "%",
                QualityStatisticsKeys.ItemVacuum => "kPa",
                _ => string.Empty
            };
            rows.Add(ComputeCapability(
                modelName,
                key,
                list,
                lsl,
                usl,
                limitsFromSnapshot,
                specFrom,
                unit,
                snapshot != null ? SnapshotKey(snapshot) : null,
                legacySpecOnly: snapshot == null));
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
            snapshot.AlgorithmCaliberKey);

    private static CapabilityRow ComputeCapability(
        string modelName,
        string itemKey,
        IReadOnlyList<double> values,
        double lsl,
        double usl,
        bool limitsFromSnapshot,
        DateTime? specFrom,
        string unit,
        string? specVersionKey,
        bool legacySpecOnly)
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
            LimitsFromSnapshot: limitsFromSnapshot,
            EnoughSamples: n >= RecommendedCapabilitySamples,
            Unit: unit,
            SpecFrom: specFrom,
            SpecVersionKey: specVersionKey,
            LegacySpecOnly: legacySpecOnly);
    }

    private static bool TryGetLimits(
        string itemKey,
        SpecSnapshot? snapshot,
        VacuumModelSetting? model,
        out double lsl,
        out double usl)
    {
        (lsl, usl) = itemKey switch
        {
            QualityStatisticsKeys.ItemFlow => snapshot != null
                ? (snapshot.QLo, snapshot.QHi)
                : model != null ? (model.QLo, model.QHi) : (0, 0),
            QualityStatisticsKeys.ItemPower => snapshot != null
                ? (snapshot.OpenPowerLo, snapshot.OpenPowerHi)
                : model != null ? (model.OpenPowerLo, model.OpenPowerHi) : (0, 0),
            QualityStatisticsKeys.ItemCurrent => snapshot != null
                ? (snapshot.OpenCurrentLo, snapshot.OpenCurrentHi)
                : model != null ? (model.OpenCurLo, model.OpenCurHi) : (0, 0),
            QualityStatisticsKeys.ItemP2 => snapshot != null
                ? (snapshot.P2Lo, snapshot.P2Hi)
                : model != null ? (model.P2Lo, model.P2Hi) : (0, 0),
            QualityStatisticsKeys.ItemEfficiency => snapshot != null
                ? (snapshot.EtaLo, snapshot.EtaHi)
                : model != null ? (model.EfficLo, model.EfficHi) : (0, 0),
            QualityStatisticsKeys.ItemVacuum => snapshot != null
                ? (snapshot.VacuumLo, snapshot.VacuumHi)
                : model != null ? (model.VacuumLo, model.VacuumHi) : (0, 0),
            _ => (0, 0)
        };

        return snapshot != null || model != null;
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
            MedianSeconds: Math.Round(Percentile(active, 0.5), 1),
            P95Seconds: Math.Round(Percentile(active, 0.95), 1),
            IdleCount: idleCount,
            IdleSeconds: Math.Round(idleSeconds, 1),
            UnitsPerHour: average > 0 ? Math.Round(3600.0 / average, 1) : 0);
    }

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        var sorted = values.OrderBy(x => x).ToList();
        if (sorted.Count == 1) return sorted[0];

        double position = (sorted.Count - 1) * percentile;
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper) return sorted[lower];

        return sorted[lower] + (sorted[upper] - sorted[lower]) * (position - lower);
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

    private static VacuumModelSetting? FindModel(
        IReadOnlyDictionary<string, VacuumModelSetting> modelByName,
        string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return null;
        return modelByName.TryGetValue(modelName, out var model) ? model : null;
    }

    private static IQueryable<TestRecord> BuildFilteredRecordQuery(
        AppDbContext db,
        QualityQuery query)
    {
        IQueryable<TestRecord> records = db.TestRecords.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.ModelName))
            records = records.Where(x => x.ModelName == query.ModelName);
        if (query.LineNum.HasValue)
            records = records.Where(x => x.LineNum == query.LineNum.Value);
        return records;
    }
}
