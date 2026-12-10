using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 质量专项分析：规格变更前后对比、不良组合（缺陷指纹）、设备事件 Pareto 与停机、
/// Cpk/余量趋势外推、测量值分布。所有结果都由区间内的记录现算，不新增表和采集字段。
///
/// 口径说明：
/// · 变更对比以规格快照版本为分界，前后各取 7 天，解决“改限值后到底有没有改善”的问题。
/// · 缺陷指纹按同一台产品上同时 NG 的测量项组合统计，单台多项超差只计一次组合。
/// · 停机沿用节拍口径：相邻两台间隔超过 10 分钟视为一次停线。
/// · 趋势预测是日桶上的线性外推，仅用于发现方向，不替代正式的过程能力判定。
/// </summary>
public class QualityAdvancedAnalysisService
{
    private const int ChangeWindowDays = 7;
    private const int MaxChangeRows = 12;
    private const int MaxPatternRows = 12;
    private const int MaxPairRows = 12;
    private const int MaxEventRows = 20;
    private const int MaxTrendRows = 20;
    private const int MaxDistributionRows = 30;
    private const int MaxTimelineRows = 400;
    private const int TimelineImpactMinutes = 30;
    private const int MinDistributionSamples = 5;
    private const int MinTrendBuckets = 4;
    private const int MinBucketSamples = 3;
    private const int BinCount = 12;
    private const double IdleThresholdSeconds = 600;
    private const double MovingRangeConstant = 1.128;
    private const double CpkCritical = 1.0;
    private const double CpkWatch = 1.33;
    private const double MarginCriticalPercent = 0;
    private const double MarginWatchPercent = 5;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly TestReportDataBuilder _builder = new();

    public QualityAdvancedAnalysisService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public virtual async Task<QualityAdvancedSummary> BuildAsync(QualityQuery query, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);

        var models = await db.VacuumSettings.AsNoTracking().ToListAsync(ct);
        var modelByName = models
            .GroupBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        IQueryable<TestRecord> q = db.TestRecords.AsNoTracking()
            .Where(x => x.AddTime >= query.RangeStart && x.AddTime < query.RangeEndExclusive);

        if (!string.IsNullOrWhiteSpace(query.ModelName))
            q = q.Where(x => x.ModelName == query.ModelName);
        if (query.LineNum.HasValue)
            q = q.Where(x => x.LineNum == query.LineNum.Value);

        var records = await q
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId)
            .ToListAsync(ct);

        var events = await db.DeviceEvents.AsNoTracking()
            .Where(x => x.Timestamp >= query.RangeStart && x.Timestamp < query.RangeEndExclusive)
            .ToListAsync(ct);

        var rows = records
            .Select(record => new RecordWithItems(record, BuildItemMap(record, modelByName)))
            .ToList();

        var downtime = BuildDowntime(records);
        var allChanges = BuildChanges(rows);
        var timeline = BuildTimeline(records, events, allChanges);

        if (records.Count == 0)
        {
            return new QualityAdvancedSummary(
                query.From,
                query.To,
                string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
                0,
                Array.Empty<ChangeComparisonRow>(),
                Array.Empty<DefectPatternRow>(),
                Array.Empty<DefectPairRow>(),
                BuildDeviceEventPareto(events),
                downtime,
                Array.Empty<TrendForecastRow>(),
                Array.Empty<DistributionRow>())
            {
                Timeline = timeline.Entries,
                TimelineTruncated = timeline.Truncated
            };
        }

        var (patterns, pairs) = BuildDefectPatterns(rows);

        return new QualityAdvancedSummary(
            query.From,
            query.To,
            string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            records.Count,
            allChanges.Take(MaxChangeRows).ToList(),
            patterns,
            pairs,
            BuildDeviceEventPareto(events),
            downtime,
            BuildTrendForecasts(rows),
            BuildDistributions(rows))
        {
            Timeline = timeline.Entries,
            TimelineTruncated = timeline.Truncated
        };
    }

    // ── 变更前后对比 ─────────────────────────────────────────────────────

    private static IReadOnlyList<ChangeComparisonRow> BuildChanges(IReadOnlyList<RecordWithItems> rows)
    {
        var result = new List<ChangeComparisonRow>();

        foreach (var modelGroup in rows
                     .GroupBy(x => x.Record.ModelName ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = modelGroup
                .OrderBy(x => x.Record.AddTime)
                .ThenBy(x => x.Record.RecId, StringComparer.Ordinal)
                .ToList();

            for (int i = 1; i < ordered.Count; i++)
            {
                var previous = ordered[i - 1].Record;
                var current = ordered[i].Record;

                var beforeSnapshot = SpecSnapshot.TryParse(previous.SpecSnapshotJson);
                var afterSnapshot = SpecSnapshot.TryParse(current.SpecSnapshotJson);
                string beforeKey = beforeSnapshot != null
                    ? QualityStatisticsService.SnapshotKey(beforeSnapshot)
                    : "__legacy__";
                string afterKey = afterSnapshot != null
                    ? QualityStatisticsService.SnapshotKey(afterSnapshot)
                    : "__legacy__";

                if (string.Equals(beforeKey, afterKey, StringComparison.Ordinal)) continue;

                DateTime changedAt = current.AddTime;
                var beforeWindow = ordered
                    .Where(x => x.Record.AddTime >= changedAt.AddDays(-ChangeWindowDays) && x.Record.AddTime < changedAt)
                    .ToList();
                var afterWindow = ordered
                    .Where(x => x.Record.AddTime >= changedAt && x.Record.AddTime < changedAt.AddDays(ChangeWindowDays))
                    .ToList();

                var changedKeys = DiffSnapshotKeys(beforeSnapshot, afterSnapshot);
                var (topItem, unit, beforeMean, afterMean, deltaPercent) =
                    FindTopItemDelta(beforeWindow, afterWindow);

                result.Add(new ChangeComparisonRow(
                    ModelName: modelGroup.Key,
                    ChangedAt: changedAt,
                    ChangedKeys: changedKeys,
                    BeforeCount: beforeWindow.Count,
                    AfterCount: afterWindow.Count,
                    BeforeOk: beforeWindow.Count(x => IsOk(x.Record.TestValue)),
                    AfterOk: afterWindow.Count(x => IsOk(x.Record.TestValue)),
                    TopItemKey: topItem,
                    TopItemUnit: unit,
                    BeforeItemMean: beforeMean,
                    AfterItemMean: afterMean,
                    ItemDeltaPercentOfWidth: deltaPercent));
            }
        }

        return result
            .OrderByDescending(x => x.ChangedAt)
            .ToList();
    }

    // ── 质量时间线 ───────────────────────────────────────────────────────

    private static (IReadOnlyList<QualityTimelineEntry> Entries, bool Truncated) BuildTimeline(
        IReadOnlyList<TestRecord> records,
        IReadOnlyList<DeviceEvent> events,
        IReadOnlyList<ChangeComparisonRow> changes)
    {
        var entries = new List<QualityTimelineEntry>(
            records.Count + events.Count + changes.Count);
        var orderedRecords = records
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId)
            .ToList();

        foreach (var group in orderedRecords
                     .GroupBy(x => new
                     {
                         At = x.AddTime.Date.AddHours(x.AddTime.Hour),
                         x.ModelName,
                         x.LineNum
                     }))
        {
            int total = group.Count();
            int ok = group.Count(x => IsOk(x.TestValue));
            entries.Add(new QualityTimelineEntry(
                Kind: QualityTimelineEntryKind.Production,
                At: group.Key.At,
                Until: group.Key.At.AddHours(1),
                ModelName: group.Key.ModelName ?? string.Empty,
                LineNum: group.Key.LineNum,
                Device: string.Empty,
                EventKind: string.Empty,
                Message: string.Empty,
                Total: total,
                Ok: ok,
                Ng: total - ok,
                BeforeTotal: 0,
                BeforeOk: 0,
                AfterTotal: 0,
                AfterOk: 0,
                ChangedKeys: Array.Empty<string>()));
        }

        foreach (var evt in events.OrderBy(x => x.Timestamp))
        {
            var (beforeTotal, beforeOk) = CountWindow(
                orderedRecords,
                evt.Timestamp.AddMinutes(-TimelineImpactMinutes),
                evt.Timestamp,
                modelName: null,
                lineNum: null);
            var (afterTotal, afterOk) = CountWindow(
                orderedRecords,
                evt.Timestamp,
                evt.Timestamp.AddMinutes(TimelineImpactMinutes),
                modelName: null,
                lineNum: null);

            entries.Add(new QualityTimelineEntry(
                Kind: QualityTimelineEntryKind.DeviceEvent,
                At: evt.Timestamp,
                Until: null,
                ModelName: string.Empty,
                LineNum: null,
                Device: evt.Device ?? string.Empty,
                EventKind: evt.Kind ?? string.Empty,
                Message: evt.Message ?? string.Empty,
                Total: 0,
                Ok: 0,
                Ng: 0,
                BeforeTotal: beforeTotal,
                BeforeOk: beforeOk,
                AfterTotal: afterTotal,
                AfterOk: afterOk,
                ChangedKeys: Array.Empty<string>()));
        }

        foreach (var change in changes)
        {
            entries.Add(new QualityTimelineEntry(
                Kind: QualityTimelineEntryKind.SpecChange,
                At: change.ChangedAt,
                Until: null,
                ModelName: change.ModelName,
                LineNum: null,
                Device: string.Empty,
                EventKind: string.Empty,
                Message: string.Empty,
                Total: 0,
                Ok: 0,
                Ng: 0,
                BeforeTotal: change.BeforeCount,
                BeforeOk: change.BeforeOk,
                AfterTotal: change.AfterCount,
                AfterOk: change.AfterOk,
                ChangedKeys: change.ChangedKeys));
        }

        for (int i = 1; i < orderedRecords.Count; i++)
        {
            var previous = orderedRecords[i - 1];
            var current = orderedRecords[i];
            if (previous.AddTime.Date != current.AddTime.Date) continue;

            double gapSeconds = (current.AddTime - previous.AddTime).TotalSeconds;
            if (gapSeconds <= IdleThresholdSeconds) continue;

            bool sameModel = string.Equals(
                previous.ModelName,
                current.ModelName,
                StringComparison.OrdinalIgnoreCase);
            bool sameLine = previous.LineNum == current.LineNum;
            var (beforeTotal, beforeOk) = CountWindow(
                orderedRecords,
                previous.AddTime.AddMinutes(-TimelineImpactMinutes),
                previous.AddTime,
                sameModel ? previous.ModelName : null,
                sameLine ? previous.LineNum : null);
            var (afterTotal, afterOk) = CountWindow(
                orderedRecords,
                current.AddTime,
                current.AddTime.AddMinutes(TimelineImpactMinutes),
                sameModel ? current.ModelName : null,
                sameLine ? current.LineNum : null);

            entries.Add(new QualityTimelineEntry(
                Kind: QualityTimelineEntryKind.Downtime,
                At: previous.AddTime,
                Until: current.AddTime,
                ModelName: sameModel ? previous.ModelName ?? string.Empty : string.Empty,
                LineNum: sameLine ? previous.LineNum : null,
                Device: string.Empty,
                EventKind: string.Empty,
                Message: string.Empty,
                Total: 0,
                Ok: 0,
                Ng: 0,
                BeforeTotal: beforeTotal,
                BeforeOk: beforeOk,
                AfterTotal: afterTotal,
                AfterOk: afterOk,
                ChangedKeys: Array.Empty<string>()));
        }

        var ordered = entries
            .OrderByDescending(x => x.At)
            .ThenBy(x => TimelineKindOrder(x.Kind))
            .ToList();
        bool truncated = ordered.Count > MaxTimelineRows;
        return (
            truncated ? ordered.Take(MaxTimelineRows).ToList() : ordered,
            truncated);
    }

    private static (int Total, int Ok) CountWindow(
        IReadOnlyList<TestRecord> records,
        DateTime from,
        DateTime to,
        string? modelName,
        int? lineNum)
    {
        int total = 0;
        int ok = 0;
        int start = LowerBoundByTime(records, from);
        for (int i = start; i < records.Count; i++)
        {
            var record = records[i];
            if (record.AddTime >= to) break;
            if (!string.IsNullOrWhiteSpace(modelName)
                && !string.Equals(record.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (lineNum.HasValue && record.LineNum != lineNum.Value) continue;

            total++;
            if (IsOk(record.TestValue)) ok++;
        }
        return (total, ok);
    }

    private static int LowerBoundByTime(IReadOnlyList<TestRecord> records, DateTime value)
    {
        int low = 0;
        int high = records.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (records[middle].AddTime < value)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private static int TimelineKindOrder(QualityTimelineEntryKind kind) => kind switch
    {
        QualityTimelineEntryKind.SpecChange => 0,
        QualityTimelineEntryKind.DeviceEvent => 1,
        QualityTimelineEntryKind.Downtime => 2,
        _ => 3
    };

    private static IReadOnlyList<string> DiffSnapshotKeys(SpecSnapshot? before, SpecSnapshot? after)
    {
        if (before == null || after == null)
            return new[] { QualityChangeKeys.Snapshot };

        var keys = new List<string>();
        if (!string.Equals(before.Steps, after.Steps, StringComparison.Ordinal))
            keys.Add(QualityChangeKeys.Steps);

        // 顺序走归一化键：老记录没有 StepOrder 字段，但当时跑的就是默认顺序，
        // 直接比 null 会把「升级」误报成一次流程变更。
        if (!string.Equals(before.StepOrderKey, after.StepOrderKey, StringComparison.Ordinal))
            keys.Add(QualityChangeKeys.StepOrder);

        if (!string.Equals(before.CalibrationProfile, after.CalibrationProfile, StringComparison.OrdinalIgnoreCase))
            keys.Add(QualityChangeKeys.Calibration);

        // 口径变化不体现在限值上，但会让整列测量值平移，必须单独报出来。
        // 老记录没有口径三项（键为 "?"）：与「有口径」相比同样算一次口径变化。
        if (!string.Equals(before.AlgorithmCaliberKey, after.AlgorithmCaliberKey, StringComparison.Ordinal))
            keys.Add(QualityChangeKeys.Caliber);

        if (Differs(before.QLo, after.QLo) || Differs(before.QHi, after.QHi))
            keys.Add(QualityStatisticsKeys.ItemFlow);
        if (Differs(before.OpenPowerLo, after.OpenPowerLo) || Differs(before.OpenPowerHi, after.OpenPowerHi))
            keys.Add(QualityStatisticsKeys.ItemPower);
        if (Differs(before.OpenCurrentLo, after.OpenCurrentLo) || Differs(before.OpenCurrentHi, after.OpenCurrentHi))
            keys.Add(QualityStatisticsKeys.ItemCurrent);
        if (Differs(before.P2Lo, after.P2Lo) || Differs(before.P2Hi, after.P2Hi))
            keys.Add(QualityStatisticsKeys.ItemP2);
        if (Differs(before.EtaLo, after.EtaLo) || Differs(before.EtaHi, after.EtaHi))
            keys.Add(QualityStatisticsKeys.ItemEfficiency);
        if (Differs(before.VacuumLo, after.VacuumLo) || Differs(before.VacuumHi, after.VacuumHi))
            keys.Add(QualityStatisticsKeys.ItemVacuum);

        if (keys.Count == 0) keys.Add(QualityChangeKeys.Snapshot);
        return keys;
    }

    private static bool Differs(double a, double b) => Math.Abs(a - b) > 1e-9;

    private static (string Key, string Unit, double? BeforeMean, double? AfterMean, double? DeltaPercent)
        FindTopItemDelta(IReadOnlyList<RecordWithItems> before, IReadOnlyList<RecordWithItems> after)
    {
        string topKey = string.Empty;
        string topUnit = string.Empty;
        double? topBefore = null;
        double? topAfter = null;
        double? topDelta = null;
        double maxAbsDelta = 0;

        foreach (string key in QualityStatisticsKeys.ItemOrder)
        {
            var beforeValues = ValuesOf(before, key);
            var afterValues = ValuesOf(after, key);
            if (beforeValues.Count == 0 || afterValues.Count == 0) continue;

            var afterItem = FindItem(after, key);
            if (afterItem == null || !afterItem.HasLimits || afterItem.Hi <= afterItem.Lo) continue;

            double beforeMean = beforeValues.Average();
            double afterMean = afterValues.Average();
            double width = afterItem.Hi - afterItem.Lo;
            double deltaPercent = Math.Round((afterMean - beforeMean) / width * 100.0, 1);

            if (Math.Abs(deltaPercent) <= maxAbsDelta) continue;
            maxAbsDelta = Math.Abs(deltaPercent);
            topKey = key;
            topUnit = afterItem.Unit;
            topBefore = Math.Round(beforeMean, 3);
            topAfter = Math.Round(afterMean, 3);
            topDelta = deltaPercent;
        }

        return (topKey, topUnit, topBefore, topAfter, topDelta);
    }

    private static List<double> ValuesOf(IReadOnlyList<RecordWithItems> rows, string key)
        => rows
            .Select(x => x.Items.TryGetValue(key, out var item) ? (double?)item.Value : null)
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .ToList();

    private static MeasuredItem? FindItem(IReadOnlyList<RecordWithItems> rows, string key)
    {
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (rows[i].Items.TryGetValue(key, out var item) && item.HasLimits)
                return item;
        }
        return null;
    }

    // ── 不良组合 / 缺陷指纹 ───────────────────────────────────────────────

    private static (IReadOnlyList<DefectPatternRow> Patterns, IReadOnlyList<DefectPairRow> Pairs)
        BuildDefectPatterns(IReadOnlyList<RecordWithItems> rows)
    {
        var ngRows = rows.Where(x => !IsOk(x.Record.TestValue)).ToList();
        if (ngRows.Count == 0)
            return (Array.Empty<DefectPatternRow>(), Array.Empty<DefectPairRow>());

        var patterns = new Dictionary<string, (List<string> Keys, int Count, HashSet<string> Models)>(StringComparer.Ordinal);
        var pairs = new Dictionary<(string A, string B), int>();

        foreach (var row in ngRows)
        {
            var failed = row.Items.Values
                .Where(x => x.Status == JudgementStatus.Ng)
                .Select(x => x.Key)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(ItemOrder)
                .ThenBy(x => x, StringComparer.Ordinal)
                .ToList();

            if (failed.Count == 0) failed.Add(QualityStatisticsKeys.UnknownReason);

            string patternKey = string.Join('+', failed);
            if (patterns.TryGetValue(patternKey, out var current))
            {
                current.Count++;
                current.Models.Add(row.Record.ModelName ?? string.Empty);
                patterns[patternKey] = current;
            }
            else
            {
                patterns[patternKey] = (failed, 1, new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    row.Record.ModelName ?? string.Empty
                });
            }

            for (int i = 0; i < failed.Count; i++)
            {
                for (int j = i + 1; j < failed.Count; j++)
                {
                    var pair = (failed[i], failed[j]);
                    pairs[pair] = pairs.GetValueOrDefault(pair) + 1;
                }
            }
        }

        var patternRows = patterns.Values
            .OrderByDescending(x => x.Count)
            .ThenBy(x => string.Join('+', x.Keys), StringComparer.Ordinal)
            .Take(MaxPatternRows)
            .Select(x => new DefectPatternRow(
                ItemKeys: x.Keys,
                Count: x.Count,
                PercentOfNg: Math.Round(x.Count * 100.0 / ngRows.Count, 1),
                Models: x.Models.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();

        var pairRows = pairs
            .OrderByDescending(x => x.Value)
            .ThenBy(x => x.Key.A, StringComparer.Ordinal)
            .ThenBy(x => x.Key.B, StringComparer.Ordinal)
            .Take(MaxPairRows)
            .Select(x => new DefectPairRow(
                ItemA: x.Key.A,
                ItemB: x.Key.B,
                Count: x.Value,
                PercentOfNg: Math.Round(x.Value * 100.0 / ngRows.Count, 1)))
            .ToList();

        return (patternRows, pairRows);
    }

    // ── 设备事件 Pareto 与停机 ────────────────────────────────────────────

    private static IReadOnlyList<DeviceEventParetoRow> BuildDeviceEventPareto(IReadOnlyList<DeviceEvent> events)
    {
        if (events.Count == 0) return Array.Empty<DeviceEventParetoRow>();

        var grouped = events
            .GroupBy(x => (Device: x.Device ?? string.Empty, Kind: x.Kind ?? string.Empty))
            .Select(g => new { g.Key.Device, g.Key.Kind, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Device, StringComparer.Ordinal)
            .ThenBy(x => x.Kind, StringComparer.Ordinal)
            .ToList();

        int total = events.Count;
        int running = 0;
        var rows = new List<DeviceEventParetoRow>(Math.Min(grouped.Count, MaxEventRows));

        foreach (var item in grouped.Take(MaxEventRows))
        {
            running += item.Count;
            rows.Add(new DeviceEventParetoRow(
                Device: item.Device,
                Kind: item.Kind,
                Count: item.Count,
                Percent: Math.Round(item.Count * 100.0 / total, 1),
                CumulativePercent: Math.Round(running * 100.0 / total, 1)));
        }

        return rows;
    }

    private static DowntimeSummary BuildDowntime(IReadOnlyList<TestRecord> records)
    {
        if (records.Count < 2) return new DowntimeSummary(0, 0, 0, 0, null);

        int stops = 0;
        double totalSeconds = 0;
        double longestSeconds = 0;
        DateTime? longestStart = null;

        for (int i = 1; i < records.Count; i++)
        {
            // 跨天间隔通常是换班/停线过夜，不计入“停线”次数，避免把夜间停产算成异常。
            if (records[i].AddTime.Date != records[i - 1].AddTime.Date) continue;

            double gap = (records[i].AddTime - records[i - 1].AddTime).TotalSeconds;
            if (gap <= IdleThresholdSeconds) continue;

            stops++;
            totalSeconds += gap;
            if (gap > longestSeconds)
            {
                longestSeconds = gap;
                longestStart = records[i - 1].AddTime;
            }
        }

        return stops == 0
            ? new DowntimeSummary(0, 0, 0, 0, null)
            : new DowntimeSummary(
                StopCount: stops,
                TotalMinutes: Math.Round(totalSeconds / 60.0, 1),
                AverageMinutes: Math.Round(totalSeconds / 60.0 / stops, 1),
                LongestMinutes: Math.Round(longestSeconds / 60.0, 1),
                LongestStopStart: longestStart);
    }

    // ── Cpk / 余量趋势预测 ────────────────────────────────────────────────

    private static IReadOnlyList<TrendForecastRow> BuildTrendForecasts(IReadOnlyList<RecordWithItems> rows)
    {
        var series = new Dictionary<(string Model, string Item), List<TrendSample>>();

        foreach (var row in rows)
        {
            foreach (var item in row.Items.Values)
            {
                if (!item.HasLimits || item.Hi <= item.Lo) continue;

                var key = (row.Record.ModelName ?? string.Empty, item.Key);
                if (!series.TryGetValue(key, out var list))
                {
                    list = new List<TrendSample>();
                    series[key] = list;
                }
                list.Add(new TrendSample(row.Record.AddTime, item.Value, item.Lo, item.Hi, item.Unit));
            }
        }

        var result = new List<TrendForecastRow>();

        foreach (var ((model, itemKey), samples) in series)
        {
            if (samples.Count < MinTrendBuckets * MinBucketSamples) continue;

            var ordered = samples.OrderBy(x => x.Time).ToList();
            var latest = ordered[^1];

            // 只在最新一套限值内做趋势，避免改限值前后混在一起解释。
            var sameLimits = ordered
                .Where(x => !Differs(x.Lo, latest.Lo) && !Differs(x.Hi, latest.Hi))
                .ToList();
            if (sameLimits.Count < MinTrendBuckets * MinBucketSamples) continue;

            var buckets = sameLimits
                .GroupBy(x => x.Time.Date)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var values = g.OrderBy(x => x.Time).Select(x => x.Value).ToList();
                    return new TrendBucket(
                        Date: g.Key,
                        Count: values.Count,
                        Cpk: ComputeCpk(values, latest.Lo, latest.Hi),
                        P5Margin: ComputeP5Margin(values, latest.Lo, latest.Hi));
                })
                .Where(x => x.Count >= MinBucketSamples)
                .ToList();

            if (buckets.Count < MinTrendBuckets) continue;

            double firstDay = buckets[0].Date.ToOADate();
            var cpkPoints = buckets
                .Where(x => x.Cpk.HasValue)
                .Select(x => (X: x.Date.ToOADate() - firstDay, Y: x.Cpk!.Value))
                .ToList();
            var marginPoints = buckets
                .Select(x => (X: x.Date.ToOADate() - firstDay, Y: x.P5Margin))
                .ToList();

            var cpkFit = LinearFit(cpkPoints);
            var marginFit = LinearFit(marginPoints);
            double lastX = buckets[^1].Date.ToOADate() - firstDay;
            double forecastX = lastX + ChangeWindowDays;

            double? forecastCpk = cpkFit.HasValue
                ? Math.Round(cpkFit.Value.Slope * forecastX + cpkFit.Value.Intercept, 2)
                : null;
            double? forecastMargin = marginFit.HasValue
                ? Math.Round(marginFit.Value.Slope * forecastX + marginFit.Value.Intercept, 1)
                : null;

            var risk = ResolveRisk(
                MinNullable(buckets[^1].Cpk, forecastCpk),
                MinNullable(buckets[^1].P5Margin, forecastMargin));

            result.Add(new TrendForecastRow(
                ModelName: model,
                ItemKey: itemKey,
                Unit: latest.Unit,
                SampleCount: sameLimits.Count,
                BucketCount: buckets.Count,
                CurrentCpk: buckets[^1].Cpk,
                ForecastCpk: forecastCpk,
                CpkDeltaPerDay: cpkFit.HasValue ? Math.Round(cpkFit.Value.Slope, 3) : null,
                CurrentP5MarginPercent: Math.Round(buckets[^1].P5Margin, 1),
                ForecastP5MarginPercent: forecastMargin,
                MarginDeltaPerDay: marginFit.HasValue ? Math.Round(marginFit.Value.Slope, 2) : null,
                Risk: risk));
        }

        return result
            .OrderByDescending(x => x.Risk)
            .ThenBy(x => x.ForecastCpk ?? x.CurrentCpk ?? double.MaxValue)
            .ThenBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => ItemOrder(x.ItemKey))
            .Take(MaxTrendRows)
            .ToList();
    }

    private static double? MinNullable(double? a, double? b) => (a, b) switch
    {
        (null, null) => null,
        (null, _) => b,
        (_, null) => a,
        _ => Math.Min(a.Value, b.Value)
    };

    private static TrendRiskLevel ResolveRisk(double? cpk, double? marginPercent)
    {
        if (cpk is double c && c < CpkCritical) return TrendRiskLevel.High;
        if (marginPercent is double m && m < MarginCriticalPercent) return TrendRiskLevel.High;
        if (cpk is double c2 && c2 < CpkWatch) return TrendRiskLevel.Watch;
        if (marginPercent is double m2 && m2 < MarginWatchPercent) return TrendRiskLevel.Watch;
        return TrendRiskLevel.Normal;
    }

    private static double? ComputeCpk(IReadOnlyList<double> values, double lo, double hi)
    {
        if (values.Count < 2) return null;
        double mean = values.Average();

        double mrSum = 0;
        for (int i = 1; i < values.Count; i++)
            mrSum += Math.Abs(values[i] - values[i - 1]);

        double sigma = mrSum / (values.Count - 1) / MovingRangeConstant;
        if (sigma <= 1e-9) return null;

        double margin = Math.Min(hi - mean, mean - lo);
        return Math.Round(margin / (3 * sigma), 2);
    }

    private static double ComputeP5Margin(IReadOnlyList<double> values, double lo, double hi)
    {
        double width = hi - lo;
        if (width <= 0) return 0;

        var margins = values
            .Select(v => Math.Min(v - lo, hi - v) / width * 100.0)
            .OrderBy(x => x)
            .ToList();
        int index = (int)Math.Floor(0.05 * (margins.Count - 1));
        return Math.Round(margins[index], 1);
    }

    private static (double Slope, double Intercept)? LinearFit(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 3) return null;

        double meanX = points.Average(p => p.X);
        double meanY = points.Average(p => p.Y);
        double sxx = 0, sxy = 0;

        foreach (var (x, y) in points)
        {
            sxx += (x - meanX) * (x - meanX);
            sxy += (x - meanX) * (y - meanY);
        }

        if (sxx <= 1e-12) return null;
        double slope = sxy / sxx;
        return (slope, meanY - slope * meanX);
    }

    // ── 测量值分布 ───────────────────────────────────────────────────────

    private static IReadOnlyList<DistributionRow> BuildDistributions(IReadOnlyList<RecordWithItems> rows)
    {
        var groups = new Dictionary<(string Model, string Item), List<DistributionSample>>();

        foreach (var row in rows)
        {
            foreach (var item in row.Items.Values)
            {
                var key = (row.Record.ModelName ?? string.Empty, item.Key);
                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<DistributionSample>();
                    groups[key] = list;
                }
                list.Add(new DistributionSample(item.Value, item.Unit, item.HasLimits, item.Lo, item.Hi));
            }
        }

        var result = new List<DistributionRow>();

        foreach (var ((model, itemKey), samples) in groups)
        {
            if (samples.Count < MinDistributionSamples) continue;

            var values = samples.Select(x => x.Value).OrderBy(x => x).ToList();
            var latestLimits = samples.Where(x => x.HasLimits).LastOrDefault();
            double? lsl = latestLimits.HasLimits ? latestLimits.Lo : null;
            double? usl = latestLimits.HasLimits ? latestLimits.Hi : null;

            double mean = values.Average();
            double std = values.Count > 1
                ? Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1))
                : 0;

            int ng = lsl.HasValue && usl.HasValue
                ? values.Count(v => v < lsl.Value || v > usl.Value)
                : 0;

            double min = values[0];
            double max = values[^1];
            var bins = BuildBins(values, min, max);

            result.Add(new DistributionRow(
                ModelName: model,
                ItemKey: itemKey,
                Unit: samples[^1].Unit ?? string.Empty,
                Count: values.Count,
                Mean: Math.Round(mean, 3),
                StdDev: Math.Round(std, 3),
                Min: Math.Round(min, 3),
                Max: Math.Round(max, 3),
                P5: Math.Round(Percentile(values, 0.05), 3),
                P95: Math.Round(Percentile(values, 0.95), 3),
                Lsl: lsl.HasValue ? Math.Round(lsl.Value, 3) : null,
                Usl: usl.HasValue ? Math.Round(usl.Value, 3) : null,
                NgCount: ng,
                Bins: bins));
        }

        return result
            .OrderBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => ItemOrder(x.ItemKey))
            .Take(MaxDistributionRows)
            .ToList();
    }

    private static IReadOnlyList<DistributionBin> BuildBins(IReadOnlyList<double> sortedValues, double min, double max)
    {
        var bins = new List<DistributionBin>(BinCount);

        if (max - min < 1e-9)
        {
            bins.Add(new DistributionBin(min, max, sortedValues.Count));
            return bins;
        }

        double width = (max - min) / BinCount;
        var counts = new int[BinCount];

        foreach (double value in sortedValues)
        {
            int index = (int)Math.Floor((value - min) / width);
            if (index >= BinCount) index = BinCount - 1;
            if (index < 0) index = 0;
            counts[index]++;
        }

        for (int i = 0; i < BinCount; i++)
        {
            double from = min + width * i;
            double to = i == BinCount - 1 ? max : min + width * (i + 1);
            bins.Add(new DistributionBin(Math.Round(from, 3), Math.Round(to, 3), counts[i]));
        }

        return bins;
    }

    private static double Percentile(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0) return 0;
        int index = (int)Math.Floor(percentile * (sortedValues.Count - 1));
        if (index < 0) index = 0;
        if (index >= sortedValues.Count) index = sortedValues.Count - 1;
        return sortedValues[index];
    }

    // ── 公共辅助 ─────────────────────────────────────────────────────────

    private IReadOnlyDictionary<string, MeasuredItem> BuildItemMap(
        TestRecord record,
        IReadOnlyDictionary<string, VacuumModelSetting> models)
    {
        models.TryGetValue(record.ModelName ?? string.Empty, out var model);
        return _builder.BuildMeasuredItems(record, model)
            .ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsOk(string? value)
        => string.Equals(value, "OK", StringComparison.OrdinalIgnoreCase);

    private static int ItemOrder(string key)
    {
        int index = Array.IndexOf(QualityStatisticsKeys.ItemOrder, key);
        return index < 0 ? int.MaxValue : index;
    }

    private sealed record RecordWithItems(
        TestRecord Record,
        IReadOnlyDictionary<string, MeasuredItem> Items);

    private readonly record struct TrendSample(
        DateTime Time,
        double Value,
        double Lo,
        double Hi,
        string Unit);

    private readonly record struct TrendBucket(
        DateTime Date,
        int Count,
        double? Cpk,
        double P5Margin);

    private readonly record struct DistributionSample(
        double Value,
        string Unit,
        bool HasLimits,
        double Lo,
        double Hi);
}
