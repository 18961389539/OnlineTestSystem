using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 空气性能曲线统计：把质量统计从「单点值」扩展到真空度–风量–吸入功率曲线层面。
///
/// 口径：
/// · 与过程能力/SPC 一致，只使用正式过程数据（剔除模拟/演示、设备异常、无效/未完成测量）；
/// · 按「机型 × 标准 × 规格版本」分组，版本键与质量/SPC 共用 QualitySpecVersion；
/// · 曲线点来自记录冻结的 CurvePointsJson（全开/效率各孔位/全闭），老记录无曲线点时计入无曲线数；
/// · 孔位统计按冻结快照的孔径匹配步骤，限值与判定开关取该步骤的分步快照；
/// · 异常曲线：无曲线、点数不足、缺失孔位、风量顺序倒挂、P2–Q 二次拟合 R² 过低、偏离组内均值曲线；
/// · 特征统计：最大吸入功率/最大风量（记录字段）、峰值点、全闭真空度、曲线饱满度、曲线偏离度。
/// </summary>
public class QualityCurveService
{
    private const string LegacyVersionKey = "__legacy__";
    private static readonly string[] MetricOrder =
    {
        QualityCurveKeys.MetricFlow,
        QualityCurveKeys.MetricInletPower,
        QualityCurveKeys.MetricEfficiency,
        QualityCurveKeys.MetricVacuum
    };

    private static readonly string[] FeatureOrder =
    {
        QualityCurveKeys.FeatureMaxAirPower,
        QualityCurveKeys.FeatureMaxFlow,
        QualityCurveKeys.FeaturePeakFlow,
        QualityCurveKeys.FeaturePeakInletPower,
        QualityCurveKeys.FeatureClosedVacuum,
        QualityCurveKeys.FeatureFullness,
        QualityCurveKeys.FeatureDeviation
    };

    private readonly IDbContextFactory<AppDbContext> _factory;

    public QualityCurveService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public virtual async Task<QualityCurveReport> BuildAsync(QualityQuery query, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var filtered = FilterRecordsInRange(db.TestRecords.AsNoTracking(), query);
        int total = await filtered.CountAsync(ct);
        var from = query.RangeStart;
        var to = query.RangeEndExclusive.AddDays(-1);
        string? modelName = string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName;
        string? standardFilter = string.IsNullOrWhiteSpace(query.Standard) ? null : query.Standard.Trim();
        if (total == 0)
            return QualityCurveReport.Empty(from, to, modelName, standardFilter);

        var records = await filtered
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
                CurvePointsJson = x.CurvePointsJson,
                MaxP2Cal = x.MaxP2Cal,
                MaxFlowCal = x.MaxFlowCal,
                TestOpenVac = x.TestOpenVac,
                TestVacuum = x.TestVacuum,
                TestVacuum1 = x.TestVacuum1,
                TestVacuum2 = x.TestVacuum2,
                TestVacuum3 = x.TestVacuum3,
                Unit = x.Unit
            })
            .ToListAsync(ct);

        var snapshots = new Dictionary<string, SpecSnapshot?>(StringComparer.Ordinal);
        var rows = new List<CurveRowData>(records.Count);
        int excluded = 0;
        foreach (var record in records)
        {
            string snapshotJson = record.SpecSnapshotJson ?? string.Empty;
            if (!snapshots.TryGetValue(snapshotJson, out var snapshot))
            {
                snapshot = SpecSnapshot.TryParse(snapshotJson);
                snapshots[snapshotJson] = snapshot;
            }

            if (QualityRecordData.ClassifyProcessData(record, snapshot) != QualityFormalExclusion.None)
            {
                excluded++;
                continue;
            }

            var points = QualityCurveAnalyzer.ParsePoints(record.CurvePointsJson);
            var byHole = QualityCurveAnalyzer.ByHole(points);
            var vacuumByHole = new Dictionary<double, double>();
            foreach (double hole in byHole.Keys)
            {
                double? vacuum = QualityCurveAnalyzer.VacuumForHole(record, snapshot, hole);
                if (vacuum.HasValue) vacuumByHole[hole] = vacuum.Value;
            }

            string standard = snapshot != null && !string.IsNullOrWhiteSpace(snapshot.Standard)
                ? snapshot.StandardKey
                : TestStandardCatalog.NormalizeCode(record.Standard);
            string specKey = snapshot != null
                ? QualityStatisticsService.SnapshotKey(snapshot)
                : LegacyVersionKey;

            rows.Add(new CurveRowData(record, snapshot, points, byHole, vacuumByHole, standard, specKey));
        }

        int formal = rows.Count;
        if (formal == 0)
            return QualityCurveReport.Empty(from, to, modelName, standardFilter, total, 0, excluded);

        var grouped = rows
            .GroupBy(r => new GroupKey(r.Record.ModelName ?? string.Empty, r.Standard, r.SpecKey))
            .OrderBy(g => g.Key.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.Standard, StringComparer.Ordinal)
            .ThenBy(g => g.Min(x => x.Record.AddTime))
            .ToList();

        var versionCounter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<CurveGroupSummary>(grouped.Count);
        foreach (var group in grouped)
        {
            string counterKey = group.Key.ModelName + "\u001F" + group.Key.Standard;
            int ordinal = versionCounter.GetValueOrDefault(counterKey) + 1;
            versionCounter[counterKey] = ordinal;
            groups.Add(BuildGroup(group.Key, "v" + ordinal.ToString(CultureInfo.InvariantCulture), group.ToList()));
        }

        int withCurve = groups.Sum(g => g.CurveRecordCount);
        return new QualityCurveReport(
            from, to, modelName, standardFilter,
            total, formal, excluded,
            withCurve, formal - withCurve,
            groups);
    }

    // ── 分组计算 ───────────────────────────────────────────────────────────

    private static CurveGroupSummary BuildGroup(GroupKey key, string versionLabel, IReadOnlyList<CurveRowData> rows)
    {
        var orderedRows = rows
            .OrderBy(r => r.Record.AddTime)
            .ThenBy(r => r.Record.RecId, StringComparer.Ordinal)
            .ToList();
        var snapshot = orderedRows.Select(r => r.Snapshot).FirstOrDefault(s => s != null);

        string flowUnit = snapshot != null
            ? QualityItemSnapshot.UnitFor(QualityStatisticsKeys.ItemFlow, snapshot, orderedRows[0].Record.Unit)
            : (string.IsNullOrWhiteSpace(orderedRows[0].Record.Unit) ? "L/s" : orderedRows[0].Record.Unit);
        string vacuumUnit = QualityItemSnapshot.UnitFor(QualityStatisticsKeys.ItemVacuum, snapshot);

        // ① 逐条记录的特征与基础异常（不依赖组内均值曲线）。
        foreach (var row in orderedRows)
            EvaluateRecord(row, snapshot);

        // ② 孔位描述统计与孔位分项能力。
        var holes = orderedRows
            .SelectMany(r => r.ByHole.Keys)
            .Distinct()
            .OrderByDescending(h => h)
            .ToList();
        var holeStats = new List<CurveHoleStat>(holes.Count);
        var capabilities = new List<CurveHoleCapabilityRow>();
        var meanP2ByHole = new Dictionary<double, double>();

        foreach (double hole in holes)
        {
            string step = QualityCurveAnalyzer.StepForHole(snapshot, hole) ?? string.Empty;
            var flowValues = new List<double>();
            var p2Values = new List<double>();
            var etaValues = new List<double>();
            var vacuumValues = new List<double>();
            foreach (var row in orderedRows)
            {
                if (!row.ByHole.TryGetValue(hole, out var values)) continue;
                flowValues.Add(values.Flow);
                p2Values.Add(values.InletPower);
                etaValues.Add(values.Efficiency);
                if (row.VacuumByHole.TryGetValue(hole, out double vacuum)) vacuumValues.Add(vacuum);
            }

            if (p2Values.Count == 0) continue;
            var (flowMean, flowStd) = MeanStd(flowValues);
            var (p2Mean, p2Std) = MeanStd(p2Values);
            var (etaMean, etaStd) = MeanStd(etaValues);
            (double? vacMean, double? vacStd) = vacuumValues.Count > 0
                ? ((double?)Math.Round(vacuumValues.Average(), 4), (double?)Math.Round(StdDev(vacuumValues), 4))
                : (null, null);
            holeStats.Add(new CurveHoleStat(
                hole, step, p2Values.Count,
                Math.Round(flowMean, 4), Math.Round(flowStd, 4),
                Math.Round(p2Mean, 4), Math.Round(p2Std, 4),
                Math.Round(etaMean, 4), Math.Round(etaStd, 4),
                vacMean, vacStd));
            meanP2ByHole[hole] = p2Mean;

            if (step.Length == 0) continue;
            var stepLimit = snapshot?.StepLimit(step);
            if (stepLimit == null) continue;

            AddHoleCapability(capabilities, key, versionLabel, snapshot, step, stepLimit, hole,
                QualityCurveKeys.MetricFlow, flowValues);
            AddHoleCapability(capabilities, key, versionLabel, snapshot, step, stepLimit, hole,
                QualityCurveKeys.MetricInletPower, p2Values);
            AddHoleCapability(capabilities, key, versionLabel, snapshot, step, stepLimit, hole,
                QualityCurveKeys.MetricEfficiency, etaValues);
            AddHoleCapability(capabilities, key, versionLabel, snapshot, step, stepLimit, hole,
                QualityCurveKeys.MetricVacuum, vacuumValues);
        }

        // ③ 组内均值曲线偏离度（以各组均值曲线的 P2 峰值为归一化基准）。
        double peakMeanP2 = meanP2ByHole.Count > 0 ? meanP2ByHole.Values.Max() : 0;
        if (peakMeanP2 > 1e-9)
        {
            foreach (var row in orderedRows)
            {
                if (row.ByHole.Count == 0) continue;
                var deviations = new List<(double Hole, double Percent)>();
                foreach (var (hole, values) in row.ByHole)
                {
                    if (!meanP2ByHole.TryGetValue(hole, out double mean)) continue;
                    double deviationPct = Math.Abs(values.InletPower - mean) / peakMeanP2 * 100.0;
                    deviations.Add((hole, deviationPct));
                }
                if (deviations.Count == 0) continue;

                double meanDeviation = Math.Round(deviations.Average(x => x.Percent), 2);
                row.Features[QualityCurveKeys.FeatureDeviation] = meanDeviation;
                var worst = deviations.OrderByDescending(x => x.Percent).First();
                if (worst.Percent > QualityCurveKeys.DeviationOutlierPercent)
                {
                    row.Anomalies.Add(Anomaly(
                        QualityCurveKeys.AnomalyDeviationOutlier, row,
                        QualityCurveKeys.MetricInletPower, worst.Hole,
                        Math.Round(worst.Percent, 2), QualityCurveKeys.DeviationOutlierPercent,
                        string.Format(CultureInfo.InvariantCulture,
                            "P2 at hole {0:0.###} mm deviates {1:0.0}% from the group mean curve (threshold {2:0.0}%)",
                            worst.Hole, worst.Percent, QualityCurveKeys.DeviationOutlierPercent)));
                }
            }
        }

        // ④ 特征统计。
        var features = BuildFeatureRows(orderedRows, key.SpecKey, flowUnit, vacuumUnit);

        // ⑤ 异常汇总（计数全量，明细按时间倒序限量）。
        var allAnomalies = orderedRows
            .SelectMany(r => r.Anomalies)
            .OrderByDescending(a => a.Time)
            .ThenBy(a => a.RecId, StringComparer.Ordinal)
            .ThenBy(a => a.Kind, StringComparer.Ordinal)
            .ToList();
        var anomalyCounts = allAnomalies
            .GroupBy(a => a.Kind, StringComparer.Ordinal)
            .Select(g => new CurveAnomalyCount(g.Key, g.Count()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Kind, StringComparer.Ordinal)
            .ToList();
        var anomalyRows = allAnomalies.Take(QualityCurveKeys.MaxAnomaliesPerGroup).ToList();

        int curveCount = orderedRows.Count(r => r.Points.Count > 0);
        return new CurveGroupSummary(
            GroupKey: key.ModelName + "\u001F" + key.Standard + "\u001F" + key.SpecKey,
            ModelName: key.ModelName,
            Standard: key.Standard,
            SpecVersionKey: key.SpecKey,
            VersionLabel: versionLabel,
            SpecFrom: orderedRows[0].Record.AddTime,
            FlowUnit: flowUnit,
            VacuumUnit: vacuumUnit,
            RecordCount: orderedRows.Count,
            CurveRecordCount: curveCount,
            NoCurveCount: orderedRows.Count - curveCount,
            Holes: holeStats,
            Capabilities: capabilities,
            Features: features,
            Anomalies: anomalyRows,
            AnomalyTotal: allAnomalies.Count,
            AnomalyCounts: anomalyCounts);
    }

    private static void EvaluateRecord(CurveRowData row, SpecSnapshot? snapshot)
    {
        if (row.Points.Count == 0)
        {
            row.Anomalies.Add(Anomaly(
                QualityCurveKeys.AnomalyNoCurve, row, null, null, null, null,
                "No curve points recorded (CurvePointsJson is empty or invalid)"));
            return;
        }

        if (row.Points.Count < QualityCurveKeys.MinPointsForCurve)
        {
            row.Anomalies.Add(Anomaly(
                QualityCurveKeys.AnomalyInsufficientPoints, row, null, null,
                row.Points.Count, QualityCurveKeys.MinPointsForCurve,
                string.Format(CultureInfo.InvariantCulture,
                    "Curve has only {0} point(s); at least {1} required",
                    row.Points.Count, QualityCurveKeys.MinPointsForCurve)));
        }

        var peak = QualityCurveAnalyzer.FindPeakPoint(row.Points);
        if (peak != null)
        {
            row.Features[QualityCurveKeys.FeaturePeakFlow] = peak.TestQ;
            row.Features[QualityCurveKeys.FeaturePeakInletPower] = peak.TestP2;
        }

        if (double.IsFinite(row.Record.MaxP2Cal) && row.Record.MaxP2Cal > 0)
            row.Features[QualityCurveKeys.FeatureMaxAirPower] = row.Record.MaxP2Cal;
        if (double.IsFinite(row.Record.MaxFlowCal) && row.Record.MaxFlowCal > 0)
            row.Features[QualityCurveKeys.FeatureMaxFlow] = row.Record.MaxFlowCal;

        double? fullness = QualityCurveAnalyzer.ComputeFullnessPercent(row.Points);
        if (fullness.HasValue) row.Features[QualityCurveKeys.FeatureFullness] = fullness.Value;

        double? r2 = QualityCurveAnalyzer.ComputeQuadraticR2(row.Points);
        if (r2.HasValue && r2.Value < QualityCurveKeys.ShapeFitMinR2)
        {
            row.Anomalies.Add(Anomaly(
                QualityCurveKeys.AnomalyShapeFit, row, QualityCurveKeys.MetricInletPower, null,
                r2.Value, QualityCurveKeys.ShapeFitMinR2,
                string.Format(CultureInfo.InvariantCulture,
                    "P2-Q quadratic fit R2 {0:0.00} is below {1:0.00}",
                    r2.Value, QualityCurveKeys.ShapeFitMinR2)));
        }

        var flowViolation = QualityCurveAnalyzer.FindFlowOrderViolation(row.Points);
        if (flowViolation.HasValue)
        {
            var v = flowViolation.Value;
            row.Anomalies.Add(Anomaly(
                QualityCurveKeys.AnomalyFlowOrder, row, QualityCurveKeys.MetricFlow, v.LowerHoleMm,
                Math.Round(v.LowerHoleFlow, 4),
                Math.Round(v.HigherHoleFlow * (1 + QualityCurveKeys.FlowOrderTolerancePercent / 100.0), 4),
                string.Format(CultureInfo.InvariantCulture,
                    "Flow at smaller hole {0:0.###} mm ({1:0.###}) exceeds larger hole {2:0.###} mm ({3:0.###})",
                    v.LowerHoleMm, v.LowerHoleFlow, v.HigherHoleMm, v.HigherHoleFlow)));
        }

        var expectedHoles = QualityCurveAnalyzer.ExpectedHoles(snapshot);
        if (expectedHoles.Count > 0)
        {
            foreach (double expected in expectedHoles)
            {
                bool present = row.ByHole.Keys.Any(h => Math.Abs(h - expected) <= 0.01);
                if (present) continue;
                row.Anomalies.Add(Anomaly(
                    QualityCurveKeys.AnomalyMissingHole, row, null, expected, null, null,
                    string.Format(CultureInfo.InvariantCulture,
                        "Curve point for hole {0:0.###} mm is missing", expected)));
            }
        }

        if (row.ByHole.Keys.Any(h => h <= 0.001))
        {
            double? closedVacuum = QualityCurveAnalyzer.VacuumForHole(row.Record, snapshot, 0);
            if (closedVacuum.HasValue)
                row.Features[QualityCurveKeys.FeatureClosedVacuum] = closedVacuum.Value;
        }
    }

    private static void AddHoleCapability(
        List<CurveHoleCapabilityRow> target,
        GroupKey key,
        string versionLabel,
        SpecSnapshot? snapshot,
        string step,
        SpecStepLimit stepLimit,
        double hole,
        string metricKey,
        IReadOnlyList<double> values)
    {
        if (values.Count < 2) return;
        string? judgeKey = QualityCurveAnalyzer.MetricJudgeKey(metricKey);
        if (judgeKey == null || !stepLimit.IsJudged(judgeKey)) return;

        double lo = stepLimit.GetLower(judgeKey);
        double hi = stepLimit.GetUpper(judgeKey);
        if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi <= lo) return;

        var result = QualityCapabilityCalculator.Compute(values, lo, hi);
        string unit = QualityItemSnapshot.UnitFor(QualityCurveAnalyzer.MetricUnitKey(metricKey), snapshot);
        target.Add(new CurveHoleCapabilityRow(
            ModelName: key.ModelName,
            HoleSizeMm: hole,
            Step: step,
            MetricKey: metricKey,
            Unit: unit,
            Count: values.Count,
            Mean: Math.Round(result.Mean, 4),
            StdDev: Math.Round(result.SigmaOverall, 4),
            Lsl: result.Lsl,
            Usl: result.Usl,
            Cp: result.Cp,
            Cpk: result.Cpk,
            Pp: result.Pp,
            Ppk: result.Ppk,
            SpecVersionKey: key.SpecKey)
        {
            Method = result.Method,
            CpkLower = result.CpkLower,
            CpkUpper = result.CpkUpper,
            PpkLower = result.PpkLower,
            PpkUpper = result.PpkUpper,
            NonNormalPp = result.NonNormalPp,
            NonNormalPpk = result.NonNormalPpk
        });
    }

    private static List<CurveFeatureRow> BuildFeatureRows(
        IReadOnlyList<CurveRowData> rows,
        string specVersionKey,
        string flowUnit,
        string vacuumUnit)
    {
        var result = new List<CurveFeatureRow>(FeatureOrder.Length);
        foreach (string featureKey in FeatureOrder)
        {
            var values = new List<double>();
            foreach (var row in rows)
            {
                if (row.Features.TryGetValue(featureKey, out double value) && double.IsFinite(value))
                    values.Add(value);
            }
            if (values.Count == 0) continue;

            var sorted = values.OrderBy(x => x).ToList();
            var (mean, std) = MeanStd(values);
            string unit = featureKey switch
            {
                QualityCurveKeys.FeatureMaxAirPower or QualityCurveKeys.FeaturePeakInletPower => "W",
                QualityCurveKeys.FeatureMaxFlow or QualityCurveKeys.FeaturePeakFlow => flowUnit,
                QualityCurveKeys.FeatureClosedVacuum => vacuumUnit,
                QualityCurveKeys.FeatureFullness or QualityCurveKeys.FeatureDeviation => "%",
                _ => string.Empty
            };
            result.Add(new CurveFeatureRow(
                FeatureKey: featureKey,
                Unit: unit,
                Count: sorted.Count,
                Mean: Math.Round(mean, 4),
                StdDev: Math.Round(std, 4),
                Min: Math.Round(sorted[0], 4),
                Max: Math.Round(sorted[^1], 4),
                P5: Math.Round(QualityCapabilityCalculator.PercentileInterpolated(sorted, 0.05), 4),
                P95: Math.Round(QualityCapabilityCalculator.PercentileInterpolated(sorted, 0.95), 4),
                SpecVersionKey: specVersionKey));
        }
        return result;
    }

    private static CurveAnomalyRow Anomaly(
        string kind,
        CurveRowData row,
        string? metricKey,
        double? holeSizeMm,
        double? value,
        double? threshold,
        string message)
        => new(
            Kind: kind,
            RecId: row.Record.RecId ?? string.Empty,
            Sn: row.Record.Sn ?? string.Empty,
            Time: row.Record.AddTime,
            ModelName: row.Record.ModelName ?? string.Empty,
            SpecVersionKey: row.SpecKey,
            MetricKey: metricKey,
            HoleSizeMm: holeSizeMm,
            Value: value,
            Threshold: threshold,
            Message: message);

    private static (double Mean, double Std) MeanStd(IReadOnlyList<double> values)
        => (values.Count > 0 ? values.Average() : 0, StdDev(values));

    private static double StdDev(IReadOnlyList<double> values)
    {
        int n = values.Count;
        if (n < 2) return 0;
        double mean = values.Average();
        double sumSq = 0;
        foreach (double value in values)
        {
            double d = value - mean;
            sumSq += d * d;
        }
        return Math.Sqrt(sumSq / (n - 1));
    }

    private static IQueryable<TestRecord> FilterRecordsInRange(IQueryable<TestRecord> records, QualityQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.ModelName))
            records = records.Where(x => x.ModelName == query.ModelName);
        if (query.LineNum.HasValue)
            records = records.Where(x => x.LineNum == query.LineNum.Value);
        if (!string.IsNullOrWhiteSpace(query.Standard))
        {
            string standard = query.Standard.Trim();
            records = records.Where(x => x.Standard == standard);
        }
        return records.Where(x => x.AddTime >= query.RangeStart && x.AddTime < query.RangeEndExclusive);
    }

    private sealed record GroupKey(string ModelName, string Standard, string SpecKey);

    private sealed class CurveRowData
    {
        public CurveRowData(
            TestRecord record,
            SpecSnapshot? snapshot,
            IReadOnlyList<LegacyCurvePoint> points,
            IReadOnlyDictionary<double, CurveHoleValues> byHole,
            IReadOnlyDictionary<double, double> vacuumByHole,
            string standard,
            string specKey)
        {
            Record = record;
            Snapshot = snapshot;
            Points = points;
            ByHole = byHole;
            VacuumByHole = vacuumByHole;
            Standard = standard;
            SpecKey = specKey;
        }

        public TestRecord Record { get; }
        public SpecSnapshot? Snapshot { get; }
        public IReadOnlyList<LegacyCurvePoint> Points { get; }
        public IReadOnlyDictionary<double, CurveHoleValues> ByHole { get; }
        public IReadOnlyDictionary<double, double> VacuumByHole { get; }
        public string Standard { get; }
        public string SpecKey { get; }
        public Dictionary<string, double> Features { get; } = new(StringComparer.Ordinal);
        public List<CurveAnomalyRow> Anomalies { get; } = new();
    }
}
