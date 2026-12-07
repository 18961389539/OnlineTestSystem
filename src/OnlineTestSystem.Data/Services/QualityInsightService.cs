using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 质量深入分析：一次通过率/复测、环境相关性、标定档对比与性能余量。
///
/// 所有结果都由区间内的测试记录现算，不新增表，也不改变现有判定口径。
/// 限值优先取记录内规格快照，旧记录无快照时回退当前机型，并在结果中标记。
/// </summary>
public class QualityInsightService
{
    private const int MaxRecordsForFastAnalysis = 50_000;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly TestReportDataBuilder _builder = new();

    public QualityInsightService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public virtual async Task<QualityInsightSummary> BuildAsync(QualityQuery query, CancellationToken ct = default)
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

        var records = await q
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId)
            .ToListAsync(ct);

        if (records.Count == 0)
            return QualityInsightSummary.Empty(query.From, query.To, query.ModelName);

        var rows = records
            .Select(record => new RecordWithItems(record, BuildItemMap(record, modelByName)))
            .ToList();

        var (environment, excludedEnvironment) = BuildEnvironment(rows);

        return new QualityInsightSummary(
            From: query.From,
            To: query.To,
            ModelName: string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
            RecordsAnalyzed: records.Count,
            MissingSnapshotRecords: records.Count(x => string.IsNullOrWhiteSpace(x.SpecSnapshotJson)),
            EnvironmentExcludedRecords: excludedEnvironment,
            TooManyRecords: records.Count > MaxRecordsForFastAnalysis,
            FirstPass: BuildFirstPass(records),
            Retests: BuildRetests(records),
            Environment: environment,
            Calibrations: BuildCalibration(rows),
            Margins: BuildMargins(rows));
    }

    // ── 一次通过率 / 复测 ─────────────────────────────────────────────────

    private static FirstPassStats BuildFirstPass(IReadOnlyList<TestRecord> records)
    {
        var traceable = records.Where(IsTraceableSn).ToList();
        int untraceable = records.Count - traceable.Count;

        var groups = traceable
            .GroupBy(x => x.Sn.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.AddTime).ThenBy(x => x.RecId).ToList())
            .ToList();

        int units = groups.Count;
        int firstPassOk = groups.Count(g => IsOk(g[0].TestValue));
        int finalOk = groups.Count(g => IsOk(g[^1].TestValue));
        int retested = groups.Count(g => g.Count > 1);
        int extraRecords = traceable.Count - units;
        int firstPassNg = units - firstPassOk;
        int recovered = groups.Count(g => !IsOk(g[0].TestValue) && IsOk(g[^1].TestValue));

        return new FirstPassStats(
            Units: units,
            FirstPassOk: firstPassOk,
            FinalOk: finalOk,
            RetestedUnits: retested,
            ExtraRecords: extraRecords,
            Recovered: recovered,
            FpyPercent: Percent(firstPassOk, units),
            FinalYieldPercent: Percent(finalOk, units),
            RecoveryPercent: Percent(recovered, firstPassNg),
            BarcodeTraceable: traceable.Count > 0,
            UntraceableRecords: untraceable);
    }

    private static IReadOnlyList<RetestRow> BuildRetests(IReadOnlyList<TestRecord> records)
        => records
            .Where(IsTraceableSn)
            .GroupBy(x => x.Sn.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.AddTime).ThenBy(x => x.RecId).ToList())
            .Where(g => g.Count > 1)
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => g[^1].AddTime)
            .Take(20)
            .Select(g => new RetestRow(
                Sn: g[0].Sn,
                TestCount: g.Count,
                FirstResult: g[0].TestValue,
                FinalResult: g[^1].TestValue,
                FirstTime: g[0].AddTime,
                LastTime: g[^1].AddTime))
            .ToList();

    // ── 环境相关性 ───────────────────────────────────────────────────────

    private static (IReadOnlyList<EnvironmentCorrelationRow> Rows, int Excluded) BuildEnvironment(
        IReadOnlyList<RecordWithItems> rows)
    {
        int excluded = rows.Count(x => IsDefaultEnvironment(x.Record));
        var valid = rows.Where(x => !IsDefaultEnvironment(x.Record)).ToList();

        var result = new List<EnvironmentCorrelationRow>(
            valid.Select(x => x.Record.ModelName).Distinct(StringComparer.OrdinalIgnoreCase).Count()
            * QualityStatisticsKeys.ItemOrder.Length);

        // 不同机型的量纲和性能区间不同，必须按机型分别计算，避免把 L/s 与 m³/min 混在一起。
        foreach (var modelGroup in valid
                     .GroupBy(x => x.Record.ModelName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var modelRows = modelGroup.ToList();

            foreach (string key in QualityStatisticsKeys.ItemOrder)
            {
                var samples = new List<EnvironmentSample>();
                string unit = string.Empty;

                foreach (var row in modelRows)
                {
                    if (!row.Items.TryGetValue(key, out var item)) continue;
                    if (string.IsNullOrEmpty(unit)) unit = item.Unit;
                    samples.Add(new EnvironmentSample(
                        row.Record.EnvTempC,
                        row.Record.EnvHumiRh,
                        row.Record.EnvPressureKpa,
                        item.Value));
                }

                if (samples.Count == 0) continue;

                bool enough = samples.Count >= QualityInsightKeys.MinCorrelationSamples;
                result.Add(new EnvironmentCorrelationRow(
                    ModelName: modelGroup.Key,
                    ItemKey: key,
                    Unit: unit,
                    SampleCount: samples.Count,
                    TemperatureR: enough ? Pearson(samples.Select(x => x.Temp).ToList(), samples.Select(x => x.Value).ToList()) : null,
                    HumidityR: enough ? Pearson(samples.Select(x => x.Humidity).ToList(), samples.Select(x => x.Value).ToList()) : null,
                    PressureR: enough ? Pearson(samples.Select(x => x.Pressure).ToList(), samples.Select(x => x.Value).ToList()) : null));
            }
        }

        return (result, excluded);
    }

    private static bool IsDefaultEnvironment(TestRecord record)
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        if (!string.IsNullOrWhiteSpace(snapshot?.EnvironmentSource))
        {
            return string.Equals(snapshot.EnvironmentSource, "Default", StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentSource, "Mixed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentSource, "Invalid", StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentQuality, nameof(EnvironmentDataQuality.Default), StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentQuality, nameof(EnvironmentDataQuality.Mixed), StringComparison.OrdinalIgnoreCase)
                || string.Equals(snapshot.EnvironmentQuality, nameof(EnvironmentDataQuality.Invalid), StringComparison.OrdinalIgnoreCase);
        }

        bool allZero = record.EnvTempC == 0 && record.EnvHumiRh == 0 && record.EnvPressureKpa == 0;
        bool defaults = Math.Abs(record.EnvTempC - 20.0) < 1e-9
                        && Math.Abs(record.EnvHumiRh - 60.0) < 1e-9
                        && Math.Abs(record.EnvPressureKpa - 101.3) < 1e-9;
        return allZero || defaults;
    }

    private static double? Pearson(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        int n = Math.Min(xs.Count, ys.Count);
        if (n < 3) return null;

        double meanX = 0, meanY = 0;
        for (int i = 0; i < n; i++)
        {
            meanX += xs[i];
            meanY += ys[i];
        }
        meanX /= n;
        meanY /= n;

        double sxx = 0, syy = 0, sxy = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = xs[i] - meanX;
            double dy = ys[i] - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        if (sxx <= 1e-12 || syy <= 1e-12) return null;
        return Math.Round(sxy / Math.Sqrt(sxx * syy), 3);
    }

    // ── 标定档对比 ───────────────────────────────────────────────────────

    private static IReadOnlyList<CalibrationComparisonRow> BuildCalibration(
        IReadOnlyList<RecordWithItems> rows)
        => rows
            .GroupBy(x => new
            {
                Model = x.Record.ModelName ?? string.Empty,
                Profile = ResolveProfile(x.Record)
            })
            .Select(g => new CalibrationComparisonRow(
                ModelName: g.Key.Model,
                ProfileKey: g.Key.Profile,
                Count: g.Count(),
                Ok: g.Count(x => IsOk(x.Record.TestValue)),
                Ng: g.Count(x => !IsOk(x.Record.TestValue)),
                FromSnapshot: !string.Equals(g.Key.Profile, QualityInsightKeys.UnknownProfile, StringComparison.Ordinal),
                MeanQ: Mean(g, QualityStatisticsKeys.ItemFlow),
                QUnit: UnitOf(g, QualityStatisticsKeys.ItemFlow),
                MeanP2: Mean(g, QualityStatisticsKeys.ItemP2),
                P2Unit: UnitOf(g, QualityStatisticsKeys.ItemP2),
                MeanEta: Mean(g, QualityStatisticsKeys.ItemEfficiency),
                EtaUnit: UnitOf(g, QualityStatisticsKeys.ItemEfficiency),
                MeanVacuum: Mean(g, QualityStatisticsKeys.ItemVacuum),
                VacuumUnit: UnitOf(g, QualityStatisticsKeys.ItemVacuum)))
            .OrderBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ProfileKey == QualityInsightKeys.UnknownProfile ? 1 : 0)
            .ThenBy(x => x.ProfileKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string ResolveProfile(TestRecord record)
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        return string.IsNullOrWhiteSpace(snapshot?.CalibrationProfile)
            ? QualityInsightKeys.UnknownProfile
            : snapshot!.CalibrationProfile;
    }

    private static double? Mean(IEnumerable<RecordWithItems> rows, string key)
    {
        var values = rows
            .Select(row => row.Items.TryGetValue(key, out var item) ? item.Value : (double?)null)
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .ToList();

        return values.Count > 0 ? Math.Round(values.Average(), 3) : null;
    }

    private static string UnitOf(IEnumerable<RecordWithItems> rows, string key)
        => rows
            .Select(row => row.Items.TryGetValue(key, out var item) ? item.Unit : null)
            .FirstOrDefault(unit => !string.IsNullOrWhiteSpace(unit)) ?? string.Empty;

    // ── 性能余量 ─────────────────────────────────────────────────────────

    private static IReadOnlyList<MarginRow> BuildMargins(IReadOnlyList<RecordWithItems> rows)
    {
        var groups = new Dictionary<(string Model, string Item), MarginAccumulator>();

        foreach (var row in rows)
        {
            bool hasSnapshot = !string.IsNullOrWhiteSpace(row.Record.SpecSnapshotJson);

            foreach (var item in row.Items.Values)
            {
                if (!item.HasLimits || item.Hi <= item.Lo) continue;

                double width = item.Hi - item.Lo;
                double margin = Math.Min(item.Value - item.Lo, item.Hi - item.Value) / width * 100.0;

                var key = (row.Record.ModelName ?? string.Empty, item.Key);
                if (!groups.TryGetValue(key, out var accumulator))
                {
                    accumulator = new MarginAccumulator { Unit = item.Unit };
                    groups[key] = accumulator;
                }

                accumulator.Values.Add(margin);
                if (!hasSnapshot) accumulator.MissingSnapshotCount++;
            }
        }

        return groups
            .Select(pair =>
            {
                var sorted = pair.Value.Values.OrderBy(x => x).ToList();
                double mean = Math.Round(sorted.Average(), 1);
                int p5Index = (int)Math.Floor(0.05 * (sorted.Count - 1));
                double p5 = Math.Round(sorted[p5Index], 1);
                int critical = sorted.Count(x => x < QualityInsightKeys.CriticalMarginPercent);

                return new MarginRow(
                    ModelName: pair.Key.Model,
                    ItemKey: pair.Key.Item,
                    Unit: pair.Value.Unit,
                    Count: sorted.Count,
                    MeanMarginPercent: mean,
                    P5MarginPercent: p5,
                    CriticalCount: critical,
                    MissingSnapshotCount: pair.Value.MissingSnapshotCount);
            })
            .OrderBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => ItemOrder(x.ItemKey))
            .ToList();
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

    private static bool IsTraceableSn(TestRecord record)
    {
        string sn = (record.Sn ?? string.Empty).Trim();
        if (sn.Length == 0) return false;
        if (string.Equals(sn, "NA", StringComparison.OrdinalIgnoreCase)) return false;
        return !string.Equals(sn, record.RecId, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOk(string? value)
        => string.Equals(value, "OK", StringComparison.OrdinalIgnoreCase);

    private static double Percent(int part, int total)
        => total > 0 ? Math.Round(part * 100.0 / total, 1) : 0;

    private static int ItemOrder(string key)
    {
        int index = Array.IndexOf(QualityStatisticsKeys.ItemOrder, key);
        return index < 0 ? int.MaxValue : index;
    }

    private sealed record RecordWithItems(
        TestRecord Record,
        IReadOnlyDictionary<string, MeasuredItem> Items);

    private readonly record struct EnvironmentSample(
        double Temp,
        double Humidity,
        double Pressure,
        double Value);

    private sealed class MarginAccumulator
    {
        public string Unit { get; set; } = string.Empty;
        public List<double> Values { get; } = new();
        public int MissingSnapshotCount { get; set; }
    }
}
