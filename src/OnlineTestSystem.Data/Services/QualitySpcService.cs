using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using static OnlineTestSystem.Data.Services.QualityAnalysisShared;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// SPC 过程监控：按「机型 × 标准 × 配方（规格）版本」分组输出
/// I-MR、X̄-R、EWMA、CUSUM 控制图，Cp/Cpk、Pp/Ppk，正态性检验，
/// 相关性分析、班次对比、分组 NG Pareto 与质量趋势预警。
///
/// 口径（与过程能力表、预警服务一致，避免同名指标两个数）：
/// · 正式过程数据：先剔除模拟/演示数据（Mock/Simulation 策略、SIM-/DEMO- 前缀）、
///   设备异常（TestVerdict=EquipmentError）与无效/未完成测量（Invalid/Incomplete），
///   剔除计数随结果返回，便于界面透明展示；老记录（无终态字段）按正式数据兼容。
/// · 规格限（LSL/USL）来自记录冻结的规格快照；控制限（UCL/LCL）来自过程自身波动，
///   两者在模型与界面上始终分开，不互相替代。
/// · 组内 σ 用移动极差法估计（MRbar / d2，d2=1.128），整体 σ 用样本标准差；
///   Cp/Cpk 用组内 σ，Pp/Ppk 用整体 σ。
/// · I-MR：I 图中心线取均值，±3σ；MR 图 UCL = D4(2)·MRbar（3.267）。
/// · X̄-R：子组大小默认 5（尾组不足整组时舍去），用 A2/D3/D4/d2 常数表。
/// · EWMA：λ=0.2、L=3，控制限取稳态 σ·sqrt(λ/(2-λ)) 的 ±L 倍（图上线条与判异同限，避免红点落在图内）。
/// · CUSUM：k=0.5σ、h=4σ，双边累积取 max(C+, C-) 绘制。
/// · 正态性：Anderson-Darling（均值与标准差由样本估计），p<0.05 视为偏离正态。
/// · 样本量不足（控制图 <10、能力 <30、正态性 <20、相关性 <20、X̄-R <4 组）
///   一律保留结果并打上 HasEnoughSamples=false，由界面显示提示。
/// · 每个异常点都带原始记录号 RecId（子组图带整组 RecordIds），供精确下钻。
/// </summary>
public class QualitySpcService
{
    private const string LegacyVersionKey = "__legacy__";
    private const int MinRecentForTrend = 10;
    private const int MaxTrendWarnings = 30;
    private const double TrendDirectionShare = 0.7;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly TestReportDataBuilder _builder = new();

    public QualitySpcService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public virtual async Task<SpcReport> BuildAsync(QualityQuery query, SpcOptions? options = null, CancellationToken ct = default)
    {
        var opt = Normalize(options);

        await using var db = await _factory.CreateDbContextAsync(ct);
        var records = await FilterRecordsInRange(db.TestRecords.AsNoTracking(), query)
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId)
            .ToListAsync(ct);

        int excludedSimulation = 0, excludedEquipment = 0, excludedInvalid = 0;
        var formal = new List<TestRecord>(records.Count);
        foreach (var record in records)
        {
            switch (QualityRecordData.ClassifyProcessData(record))
            {
                case QualityFormalExclusion.Simulation:
                    excludedSimulation++;
                    break;
                case QualityFormalExclusion.EquipmentAnomaly:
                    excludedEquipment++;
                    break;
                case QualityFormalExclusion.InvalidMeasurement:
                    excludedInvalid++;
                    break;
                default:
                    formal.Add(record);
                    break;
            }
        }

        var scope = new SpcDataScope(records.Count, formal.Count, excludedSimulation, excludedEquipment, excludedInvalid);
        var from = query.RangeStart;
        var to = query.RangeEndExclusive.AddDays(-1);
        string? standard = string.IsNullOrWhiteSpace(query.Standard) ? null : query.Standard.Trim();
        if (formal.Count == 0)
            return SpcReport.Empty(from, to, query.LineNum, standard, scope, opt);

        var rows = new List<Row>(formal.Count);
        foreach (var record in formal)
        {
            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            var items = new Dictionary<string, MeasuredItem>(StringComparer.Ordinal);
            foreach (var item in _builder.BuildMeasuredItems(record))
            {
                if (item.MeasurementStatus != MeasurementStatus.Measured) continue;
                if (!item.IsValidData || !double.IsFinite(item.Value)) continue;
                items[item.Key] = item;
            }

            string recordStandard = snapshot != null && !string.IsNullOrWhiteSpace(snapshot.Standard)
                ? snapshot.StandardKey
                : TestStandardCatalog.NormalizeCode(record.Standard);
            string specKey = snapshot != null
                ? QualityStatisticsService.SnapshotKey(snapshot)
                : LegacyVersionKey;
            rows.Add(new Row(record, snapshot, items, recordStandard, specKey));
        }

        var groupSource = rows
            .GroupBy(r => new GroupKey(r.Record.ModelName ?? string.Empty, r.Standard, r.SpecKey))
            .OrderBy(g => g.Key.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.Standard, StringComparer.Ordinal)
            .ThenBy(g => g.Min(x => x.Record.AddTime))
            .ToList();

        var versionCounter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<SpcGroupAnalysis>(groupSource.Count);
        var warnings = new List<SpcTrendWarning>();

        foreach (var group in groupSource)
        {
            var key = group.Key;
            string counterKey = key.ModelName + "\u001F" + key.Standard;
            int ordinal = versionCounter.GetValueOrDefault(counterKey) + 1;
            versionCounter[counterKey] = ordinal;
            string versionLabel = "v" + ordinal.ToString(CultureInfo.InvariantCulture);

            var orderedRows = group
                .OrderBy(x => x.Record.AddTime)
                .ThenBy(x => x.Record.RecId, StringComparer.Ordinal)
                .ToList();
            groups.Add(BuildGroup(key, versionLabel, orderedRows, opt, warnings));
        }

        var orderedWarnings = warnings
            .OrderByDescending(x => Math.Abs(x.DeltaPercent))
            .ThenBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => ItemOrder(x.ItemKey))
            .Take(MaxTrendWarnings)
            .ToList();

        return new SpcReport(from, to, query.LineNum, standard, scope, groups, orderedWarnings, opt);
    }

    // ── 分组 ───────────────────────────────────────────────────────────────

    private SpcGroupAnalysis BuildGroup(
        GroupKey key,
        string versionLabel,
        IReadOnlyList<Row> rows,
        SpcOptions opt,
        List<SpcTrendWarning> warnings)
    {
        var snapshot = rows.Select(x => x.Snapshot).FirstOrDefault(x => x != null);

        var series = new Dictionary<string, List<Sample>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            foreach (var (itemKey, item) in row.Items)
            {
                if (!series.TryGetValue(itemKey, out var list))
                {
                    list = new List<Sample>(rows.Count);
                    series[itemKey] = list;
                }
                list.Add(new Sample(row.Record.AddTime, row.Record.RecId, item.Value));
            }
        }

        var items = new List<SpcItemAnalysis>();
        foreach (string itemKey in QualityStatisticsKeys.ItemOrder)
        {
            if (!series.TryGetValue(itemKey, out var samples) || samples.Count < 2) continue;

            double? lsl = null, usl = null;
            if (snapshot != null && TryGetLimits(itemKey, snapshot, out double lo, out double hi) && hi > lo)
            {
                lsl = lo;
                usl = hi;
            }

            string unit = UnitFor(itemKey, snapshot);
            items.Add(BuildItem(itemKey, unit, samples, lsl, usl, opt, key, versionLabel, warnings));
        }

        var (ngCount, pareto) = BuildNgPareto(rows);
        var shifts = BuildShifts(rows);
        var correlations = BuildCorrelations(rows);

        return new SpcGroupAnalysis(
            GroupKey: key.ModelName + "\u001F" + key.Standard + "\u001F" + key.SpecKey,
            ModelName: key.ModelName,
            Standard: key.Standard,
            SpecVersionKey: key.SpecKey,
            VersionLabel: versionLabel,
            SpecFrom: rows[0].Record.AddTime,
            RecordCount: rows.Count,
            NgCount: ngCount,
            Items: items,
            NgReasons: pareto,
            Shifts: shifts,
            Correlations: correlations);
    }

    private SpcItemAnalysis BuildItem(
        string itemKey,
        string unit,
        IReadOnlyList<Sample> samples,
        double? lsl,
        double? usl,
        SpcOptions opt,
        GroupKey key,
        string versionLabel,
        List<SpcTrendWarning> warnings)
    {
        var capability = BuildCapability(samples, lsl, usl);
        var normality = BuildNormality(samples);

        var (individual, individualViolations) = BuildIndividualChart(samples, itemKey);
        var (movingRange, mrViolations) = BuildMovingRangeChart(samples, itemKey);
        var (xbar, range, xrViolations) = BuildXbarRangeCharts(samples, opt, itemKey);
        var (ewma, ewmaViolations) = BuildEwmaChart(samples, opt, itemKey);
        var (cusum, cusumViolations) = BuildCusumChart(samples, opt, itemKey);

        var violations = new List<SpcViolation>(individualViolations.Count + mrViolations.Count + xrViolations.Count + ewmaViolations.Count + cusumViolations.Count);
        violations.AddRange(individualViolations);
        violations.AddRange(mrViolations);
        violations.AddRange(xrViolations);
        violations.AddRange(ewmaViolations);
        violations.AddRange(cusumViolations);
        violations = violations
            .OrderBy(x => x.Time)
            .ThenBy(x => (int)x.Chart)
            .ThenBy(x => x.Index)
            .ToList();

        var warning = BuildTrendWarning(samples, itemKey, unit, lsl, usl, opt, key, versionLabel);
        if (warning != null) warnings.Add(warning);

        return new SpcItemAnalysis(
            ItemKey: itemKey,
            Unit: unit,
            SampleCount: samples.Count,
            Lsl: lsl,
            Usl: usl,
            Capability: capability,
            Normality: normality,
            Individual: individual,
            MovingRange: movingRange,
            Xbar: xbar,
            Range: range,
            Ewma: ewma,
            Cusum: cusum,
            Violations: violations);
    }

    // ── 能力与正态性 ─────────────────────────────────────────────────────────

    private static SpcCapabilitySummary BuildCapability(IReadOnlyList<Sample> samples, double? lsl, double? usl)
    {
        int n = samples.Count;
        double mean = samples.Average(x => x.Value);
        double sumSq = 0;
        foreach (var sample in samples) sumSq += (sample.Value - mean) * (sample.Value - mean);
        double sigmaOverall = n > 1 ? Math.Sqrt(sumSq / (n - 1)) : 0;

        double mrSum = 0;
        for (int i = 1; i < n; i++) mrSum += Math.Abs(samples[i].Value - samples[i - 1].Value);
        double mrBar = n > 1 ? mrSum / (n - 1) : 0;
        double sigmaWithin = mrBar > 0 ? mrBar / SpcThresholds.MovingRangeD2 : 0;

        bool hasSpec = lsl.HasValue && usl.HasValue && usl.Value > lsl.Value;
        double? cp = null, cpk = null, pp = null, ppk = null;
        if (hasSpec)
        {
            double width = usl!.Value - lsl!.Value;
            double margin = Math.Min(usl.Value - mean, mean - lsl.Value);
            if (sigmaWithin > 1e-12)
            {
                cp = Math.Round(width / (6 * sigmaWithin), 3);
                cpk = Math.Round(margin / (3 * sigmaWithin), 3);
            }
            if (sigmaOverall > 1e-12)
            {
                pp = Math.Round(width / (6 * sigmaOverall), 3);
                ppk = Math.Round(margin / (3 * sigmaOverall), 3);
            }
        }

        return new SpcCapabilitySummary(
            Count: n,
            Mean: mean,
            SigmaWithin: sigmaWithin,
            SigmaOverall: sigmaOverall,
            Lsl: lsl,
            Usl: usl,
            Cp: cp,
            Cpk: cpk,
            Pp: pp,
            Ppk: ppk,
            HasSpecLimits: hasSpec,
            HasEnoughSamples: n >= SpcThresholds.RecommendedSamples,
            RecommendedSamples: SpcThresholds.RecommendedSamples);
    }

    private static SpcNormalitySummary BuildNormality(IReadOnlyList<Sample> samples)
    {
        int n = samples.Count;
        var values = samples.Select(x => x.Value).OrderBy(x => x).ToList();
        double mean = values.Average();
        double s = n > 1 ? Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (n - 1)) : 0;

        double skewness = 0, kurtosis = 0;
        if (n >= 3 && s > 1e-12)
        {
            double m3 = 0, m4 = 0;
            foreach (double v in values)
            {
                double z = (v - mean) / s;
                m3 += z * z * z;
                m4 += z * z * z * z;
            }
            skewness = n / ((n - 1.0) * (n - 2.0)) * m3;
            if (n >= 4)
            {
                kurtosis = n * (n + 1.0) / ((n - 1.0) * (n - 2.0) * (n - 3.0)) * m4
                           - 3.0 * (n - 1.0) * (n - 1.0) / ((n - 2.0) * (n - 3.0));
            }
        }

        bool enough = n >= SpcThresholds.MinNormalitySamples;
        if (n < 8 || s <= 1e-12)
        {
            return new SpcNormalitySummary(
                n,
                Math.Round(skewness, 3),
                Math.Round(kurtosis, 3),
                0,
                1,
                SpcNormalityVerdict.NotEvaluated,
                enough,
                SpcThresholds.MinNormalitySamples);
        }

        // Anderson-Darling（均值与标准差由样本估计 → A2* 修正 + Stephens 近似 p 值）
        double ad = 0;
        for (int i = 0; i < n; i++)
        {
            double zLow = (values[i] - mean) / s;
            double zHigh = (values[n - 1 - i] - mean) / s;
            double cdfLow = Math.Clamp(NormalCdf(zLow), 1e-300, 1 - 1e-16);
            double cdfHigh = Math.Clamp(NormalCdf(zHigh), 1e-300, 1 - 1e-16);
            ad += (2 * (i + 1) - 1.0) * (Math.Log(cdfLow) + Math.Log(1 - cdfHigh));
        }
        double a2 = -n - ad / n;
        double a2Star = a2 * (1 + 0.75 / n + 2.25 / (n * n));
        double p = AndersonDarlingPValue(a2Star);

        var verdict = !enough
            ? SpcNormalityVerdict.NotEvaluated
            : p >= 0.05
                ? SpcNormalityVerdict.Normal
                : p >= 0.01
                    ? SpcNormalityVerdict.Suspect
                    : SpcNormalityVerdict.NonNormal;

        return new SpcNormalitySummary(
            n,
            Math.Round(skewness, 3),
            Math.Round(kurtosis, 3),
            Math.Round(a2Star, 3),
            Math.Round(p, 4),
            verdict,
            enough,
            SpcThresholds.MinNormalitySamples);
    }

    private static double AndersonDarlingPValue(double a2Star)
    {
        double p;
        if (a2Star < 0.2)
            p = 1 - Math.Exp(-13.436 + 101.14 * a2Star - 223.73 * a2Star * a2Star);
        else if (a2Star < 0.34)
            p = 1 - Math.Exp(-8.318 + 42.796 * a2Star - 59.938 * a2Star * a2Star);
        else if (a2Star < 0.6)
            p = Math.Exp(0.9177 - 4.279 * a2Star - 1.38 * a2Star * a2Star);
        else
            p = Math.Exp(1.2937 - 5.709 * a2Star + 0.0186 * a2Star * a2Star);
        return Math.Clamp(p, 0, 1);
    }

    /// <summary>标准正态分布函数（Abramowitz-Stegun 7.1.26，误差 &lt; 1e-7）。</summary>
    private static double NormalCdf(double z)
    {
        double t = 1.0 / (1.0 + 0.2316419 * Math.Abs(z));
        double density = 0.3989422804014327 * Math.Exp(-z * z / 2.0);
        double tail = density * t * (0.319381530
                                      + t * (-0.356563782
                                              + t * (1.781477937
                                                     + t * (-1.821255978 + t * 1.330274429))));
        return z >= 0 ? 1 - tail : tail;
    }

    // ── I-MR ────────────────────────────────────────────────────────────────

    private static (SpcControlSeries Series, List<SpcViolation> Violations) BuildIndividualChart(
        IReadOnlyList<Sample> samples,
        string itemKey)
    {
        int n = samples.Count;
        var values = new double[n];
        for (int i = 0; i < n; i++) values[i] = samples[i].Value;

        double center = values.Average();
        double mrBar = 0;
        if (n >= 2)
        {
            double sum = 0;
            for (int i = 1; i < n; i++) sum += Math.Abs(values[i] - values[i - 1]);
            mrBar = sum / (n - 1);
        }
        double sigma = mrBar > 0 ? mrBar / SpcThresholds.MovingRangeD2 : 0;
        double ucl = center + 3 * sigma;
        double lcl = center - 3 * sigma;

        var rules = new string[n];
        if (sigma > 1e-12)
        {
            for (int i = 0; i < n; i++)
                if (values[i] > ucl || values[i] < lcl) rules[i] = SpcRuleKeys.BeyondLimits;

            int run = 0;
            bool? side = null;
            for (int i = 0; i < n; i++)
            {
                if (Math.Abs(values[i] - center) < 1e-12)
                {
                    run = 0;
                    side = null;
                    continue;
                }
                bool above = values[i] > center;
                run = side.HasValue && side.Value == above ? run + 1 : 1;
                side = above;
                if (run >= SpcThresholds.RunLength && string.IsNullOrEmpty(rules[i]))
                    rules[i] = SpcRuleKeys.RunShift;
            }
        }

        var violations = new List<SpcViolation>();
        var points = new List<SpcPlotPoint>(n);
        for (int i = 0; i < n; i++)
        {
            string rule = rules[i] ?? SpcRuleKeys.None;
            bool bad = rule.Length > 0;
            points.Add(new SpcPlotPoint(i, samples[i].Time, values[i], samples[i].RecId, bad, rule));
            if (!bad) continue;

            double limit;
            string sideLabel;
            string detail;
            if (rule == SpcRuleKeys.BeyondLimits)
            {
                bool above = values[i] >= center;
                sideLabel = above ? "UCL" : "LCL";
                limit = above ? ucl : lcl;
                detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: I={1:0.###} {2} {3}={4:0.###} (CL {5:0.###})",
                    itemKey, values[i], above ? "above" : "below", sideLabel, limit, center);
            }
            else
            {
                sideLabel = values[i] > center ? "CL+" : "CL-";
                limit = center;
                detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: {1}+ consecutive points on one side of CL {2:0.###}",
                    itemKey, SpcThresholds.RunLength, center);
            }

            violations.Add(new SpcViolation(
                SpcChartKind.Individual,
                "I",
                i,
                samples[i].Time,
                samples[i].RecId,
                values[i],
                limit,
                sideLabel,
                rule,
                detail));
        }

        var series = new SpcControlSeries(
            Kind: SpcChartKind.Individual,
            Key: "I",
            SampleCount: n,
            SubgroupSize: 1,
            CenterLine: center,
            UpperControlLimit: ucl,
            LowerControlLimit: lcl,
            HasEnoughSamples: n >= SpcThresholds.MinChartSamples && sigma > 1e-12,
            MinSamples: SpcThresholds.MinChartSamples,
            Points: points);
        return (series, violations);
    }

    private static (SpcControlSeries Series, List<SpcViolation> Violations) BuildMovingRangeChart(
        IReadOnlyList<Sample> samples,
        string itemKey)
    {
        int n = samples.Count;
        var points = new List<SpcPlotPoint>();
        var violations = new List<SpcViolation>();
        double mrBar = 0, mrUcl = 0;

        if (n >= 2)
        {
            var ranges = new double[n - 1];
            double sum = 0;
            for (int i = 1; i < n; i++)
            {
                double mr = Math.Abs(samples[i].Value - samples[i - 1].Value);
                ranges[i - 1] = mr;
                sum += mr;
            }
            mrBar = sum / ranges.Length;
            mrUcl = SpcThresholds.MovingRangeD4 * mrBar;

            for (int k = 0; k < ranges.Length; k++)
            {
                var sample = samples[k + 1];
                bool bad = mrUcl > 1e-12 && ranges[k] > mrUcl;
                points.Add(new SpcPlotPoint(
                    k,
                    sample.Time,
                    ranges[k],
                    sample.RecId,
                    bad,
                    bad ? SpcRuleKeys.MovingRange : SpcRuleKeys.None));
                if (!bad) continue;

                violations.Add(new SpcViolation(
                    SpcChartKind.MovingRange,
                    "MR",
                    k,
                    sample.Time,
                    sample.RecId,
                    ranges[k],
                    mrUcl,
                    "UCL",
                    SpcRuleKeys.MovingRange,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}: MR={1:0.###} > MR UCL {2:0.###} (MRbar {3:0.###})",
                        itemKey, ranges[k], mrUcl, mrBar)));
            }
        }

        var series = new SpcControlSeries(
            Kind: SpcChartKind.MovingRange,
            Key: "MR",
            SampleCount: n,
            SubgroupSize: 1,
            CenterLine: mrBar,
            UpperControlLimit: mrUcl,
            LowerControlLimit: 0,
            HasEnoughSamples: n >= SpcThresholds.MinChartSamples && mrUcl > 1e-12,
            MinSamples: SpcThresholds.MinChartSamples,
            Points: points);
        return (series, violations);
    }

    // ── X̄-R ─────────────────────────────────────────────────────────────────

    private static (SpcControlSeries? Xbar, SpcControlSeries? Range, List<SpcViolation> Violations)
        BuildXbarRangeCharts(IReadOnlyList<Sample> samples, SpcOptions opt, string itemKey)
    {
        int n = opt.SubgroupSize;
        int subgroupCount = samples.Count / n;
        if (subgroupCount < 1)
            return (null, null, new List<SpcViolation>());

        var c = SubgroupConstants(n);
        var means = new double[subgroupCount];
        var ranges = new double[subgroupCount];
        var reps = new List<SubgroupRepresentative>(subgroupCount);

        for (int g = 0; g < subgroupCount; g++)
        {
            int start = g * n;
            double sum = 0, min = double.MaxValue, max = double.MinValue;
            var ids = new List<string>(n);
            for (int j = 0; j < n; j++)
            {
                var sample = samples[start + j];
                sum += sample.Value;
                if (sample.Value < min) min = sample.Value;
                if (sample.Value > max) max = sample.Value;
                ids.Add(sample.RecId);
            }

            double mean = sum / n;
            int repIndex = start;
            double repDeviation = -1;
            for (int j = 0; j < n; j++)
            {
                double deviation = Math.Abs(samples[start + j].Value - mean);
                if (deviation > repDeviation)
                {
                    repDeviation = deviation;
                    repIndex = start + j;
                }
            }

            means[g] = mean;
            ranges[g] = max - min;
            reps.Add(new SubgroupRepresentative(
                samples[start + n - 1].Time,
                samples[repIndex].RecId,
                ids));
        }

        double grandMean = means.Average();
        double rBar = ranges.Average();
        double xUcl = grandMean + c.A2 * rBar;
        double xLcl = grandMean - c.A2 * rBar;
        double rUcl = c.D4 * rBar;
        double rLcl = c.D3 * rBar;

        var violations = new List<SpcViolation>();
        bool enoughSubgroups = subgroupCount >= SpcThresholds.MinSubgroups;
        int minSamples = n * SpcThresholds.MinSubgroups;

        // X̄ 图
        var xRules = new string[subgroupCount];
        if (rBar > 1e-12)
        {
            for (int i = 0; i < subgroupCount; i++)
                if (means[i] > xUcl || means[i] < xLcl) xRules[i] = SpcRuleKeys.BeyondLimits;

            int run = 0;
            bool? side = null;
            for (int i = 0; i < subgroupCount; i++)
            {
                if (Math.Abs(means[i] - grandMean) < 1e-12)
                {
                    run = 0;
                    side = null;
                    continue;
                }
                bool above = means[i] > grandMean;
                run = side.HasValue && side.Value == above ? run + 1 : 1;
                side = above;
                if (run >= SpcThresholds.RunLength && string.IsNullOrEmpty(xRules[i]))
                    xRules[i] = SpcRuleKeys.RunShift;
            }
        }

        var xPoints = new List<SpcPlotPoint>(subgroupCount);
        for (int i = 0; i < subgroupCount; i++)
        {
            string rule = xRules[i] ?? SpcRuleKeys.None;
            bool bad = rule.Length > 0;
            xPoints.Add(new SpcPlotPoint(i, reps[i].Time, means[i], reps[i].RecId, bad, rule)
            {
                RecordIds = reps[i].RecordIds
            });
            if (!bad) continue;

            double limit;
            string sideLabel;
            string detail;
            if (rule == SpcRuleKeys.BeyondLimits)
            {
                bool above = means[i] >= grandMean;
                sideLabel = above ? "UCL" : "LCL";
                limit = above ? xUcl : xLcl;
                detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: Xbar={1:0.###} {2} {3}={4:0.###} (Xbarbar {5:0.###}, n={6})",
                    itemKey, means[i], above ? "above" : "below", sideLabel, limit, grandMean, n);
            }
            else
            {
                sideLabel = means[i] > grandMean ? "CL+" : "CL-";
                limit = grandMean;
                detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: {1}+ consecutive subgroup means on one side of CL {2:0.###} (n={3})",
                    itemKey, SpcThresholds.RunLength, grandMean, n);
            }

            violations.Add(new SpcViolation(
                SpcChartKind.Xbar,
                "Xbar",
                i,
                reps[i].Time,
                reps[i].RecId,
                means[i],
                limit,
                sideLabel,
                rule,
                detail)
            {
                RecordIds = reps[i].RecordIds
            });
        }

        // R 图
        var rPoints = new List<SpcPlotPoint>(subgroupCount);
        for (int i = 0; i < subgroupCount; i++)
        {
            bool bad = rBar > 1e-12 && (ranges[i] > rUcl || (rLcl > 0 && ranges[i] < rLcl));
            rPoints.Add(new SpcPlotPoint(
                i,
                reps[i].Time,
                ranges[i],
                reps[i].RecId,
                bad,
                bad ? SpcRuleKeys.RangeOut : SpcRuleKeys.None)
            {
                RecordIds = reps[i].RecordIds
            });
            if (!bad) continue;

            bool above = ranges[i] > rUcl;
            double limit = above ? rUcl : rLcl;
            violations.Add(new SpcViolation(
                SpcChartKind.Range,
                "R",
                i,
                reps[i].Time,
                reps[i].RecId,
                ranges[i],
                limit,
                above ? "UCL" : "LCL",
                SpcRuleKeys.RangeOut,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: R={1:0.###} {2} R {3}={4:0.###} (Rbar {5:0.###}, n={6})",
                    itemKey, ranges[i], above ? "above" : "below", above ? "UCL" : "LCL", limit, rBar, n))
            {
                RecordIds = reps[i].RecordIds
            });
        }

        var xbarSeries = new SpcControlSeries(
            Kind: SpcChartKind.Xbar,
            Key: "Xbar",
            SampleCount: subgroupCount,
            SubgroupSize: n,
            CenterLine: grandMean,
            UpperControlLimit: xUcl,
            LowerControlLimit: xLcl,
            HasEnoughSamples: enoughSubgroups && rBar > 1e-12,
            MinSamples: minSamples,
            Points: xPoints);

        var rangeSeries = new SpcControlSeries(
            Kind: SpcChartKind.Range,
            Key: "R",
            SampleCount: subgroupCount,
            SubgroupSize: n,
            CenterLine: rBar,
            UpperControlLimit: rUcl,
            LowerControlLimit: rLcl,
            HasEnoughSamples: enoughSubgroups && rBar > 1e-12,
            MinSamples: minSamples,
            Points: rPoints);

        return (xbarSeries, rangeSeries, violations);
    }

    /// <summary>子组常数表（n = 2..10）；子组大小在 Normalize 里钳制到该区间。</summary>
    private static (double A2, double D3, double D4, double D2) SubgroupConstants(int n) => n switch
    {
        2 => (1.880, 0.0, 3.267, 1.128),
        3 => (1.023, 0.0, 2.574, 1.693),
        4 => (0.729, 0.0, 2.282, 2.059),
        5 => (0.577, 0.0, 2.114, 2.326),
        6 => (0.483, 0.0, 2.004, 2.534),
        7 => (0.419, 0.076, 1.924, 2.704),
        8 => (0.373, 0.136, 1.864, 2.847),
        9 => (0.337, 0.184, 1.816, 2.970),
        _ => (0.308, 0.223, 1.777, 3.078)
    };

    // ── EWMA / CUSUM ────────────────────────────────────────────────────────

    private static (SpcControlSeries Series, List<SpcViolation> Violations) BuildEwmaChart(
        IReadOnlyList<Sample> samples,
        SpcOptions opt,
        string itemKey)
    {
        int n = samples.Count;
        double center = samples.Average(x => x.Value);
        double mrSum = 0;
        for (int i = 1; i < n; i++) mrSum += Math.Abs(samples[i].Value - samples[i - 1].Value);
        double mrBar = n > 1 ? mrSum / (n - 1) : 0;
        double sigma = mrBar > 0 ? mrBar / SpcThresholds.MovingRangeD2 : 0;

        var points = new List<SpcPlotPoint>(n);
        var violations = new List<SpcViolation>();
        if (sigma <= 1e-12)
        {
            var degenerate = new SpcControlSeries(
                SpcChartKind.Ewma, "EWMA", n, 1, center, center, center, false, SpcThresholds.MinChartSamples,
                new List<SpcPlotPoint>());
            return (degenerate, violations);
        }

        double lambda = opt.EwmaLambda;
        double l = opt.EwmaL;
        double steady = l * sigma * Math.Sqrt(lambda / (2 - lambda));
        double plottedUcl = center + steady;
        double plottedLcl = center - steady;

        double z = center;
        for (int i = 0; i < n; i++)
        {
            z = i == 0 ? center : lambda * samples[i].Value + (1 - lambda) * z;
            bool bad = z > plottedUcl || z < plottedLcl;
            string rule = bad ? SpcRuleKeys.Ewma : SpcRuleKeys.None;
            points.Add(new SpcPlotPoint(i, samples[i].Time, z, samples[i].RecId, bad, rule));
            if (!bad) continue;

            bool above = z >= center;
            violations.Add(new SpcViolation(
                SpcChartKind.Ewma,
                "EWMA",
                i,
                samples[i].Time,
                samples[i].RecId,
                z,
                above ? plottedUcl : plottedLcl,
                above ? "UCL" : "LCL",
                SpcRuleKeys.Ewma,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: EWMA z={1:0.###} {2} limit {3:0.###} (lambda {4:0.##}, L {5:0.##})",
                    itemKey, z, above ? "above UCL" : "below LCL", above ? plottedUcl : plottedLcl, lambda, l)));
        }

        var series = new SpcControlSeries(
            Kind: SpcChartKind.Ewma,
            Key: "EWMA",
            SampleCount: n,
            SubgroupSize: 1,
            CenterLine: center,
            UpperControlLimit: plottedUcl,
            LowerControlLimit: plottedLcl,
            HasEnoughSamples: n >= SpcThresholds.MinChartSamples,
            MinSamples: SpcThresholds.MinChartSamples,
            Points: points);
        return (series, violations);
    }

    private static (SpcControlSeries Series, List<SpcViolation> Violations) BuildCusumChart(
        IReadOnlyList<Sample> samples,
        SpcOptions opt,
        string itemKey)
    {
        int n = samples.Count;
        double center = samples.Average(x => x.Value);
        double mrSum = 0;
        for (int i = 1; i < n; i++) mrSum += Math.Abs(samples[i].Value - samples[i - 1].Value);
        double mrBar = n > 1 ? mrSum / (n - 1) : 0;
        double sigma = mrBar > 0 ? mrBar / SpcThresholds.MovingRangeD2 : 0;

        var points = new List<SpcPlotPoint>(n);
        var violations = new List<SpcViolation>();
        if (sigma <= 1e-12)
        {
            var degenerate = new SpcControlSeries(
                SpcChartKind.Cusum, "CUSUM", n, 1, 0, 0, 0, false, SpcThresholds.MinChartSamples,
                new List<SpcPlotPoint>());
            return (degenerate, violations);
        }

        double k = opt.CusumK * sigma;
        double h = opt.CusumH * sigma;
        double cPlus = 0, cMinus = 0;

        for (int i = 0; i < n; i++)
        {
            double deviation = samples[i].Value - center;
            cPlus = Math.Max(0, cPlus + deviation - k);
            cMinus = Math.Max(0, cMinus - deviation - k);

            double value = Math.Max(cPlus, cMinus);
            bool bad = value > h;
            string rule = bad ? SpcRuleKeys.Cusum : SpcRuleKeys.None;
            points.Add(new SpcPlotPoint(i, samples[i].Time, value, samples[i].RecId, bad, rule));
            if (!bad) continue;

            bool plus = cPlus >= cMinus;
            violations.Add(new SpcViolation(
                SpcChartKind.Cusum,
                "CUSUM",
                i,
                samples[i].Time,
                samples[i].RecId,
                value,
                h,
                plus ? "UCL" : "LCL",
                SpcRuleKeys.Cusum,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: CUSUM {1}={2:0.###} > h={3:0.###} (C+ {4:0.###}, C- {5:0.###}, k={6:0.###})",
                    itemKey, plus ? "C+" : "C-", value, h, cPlus, cMinus, k)));
        }

        var series = new SpcControlSeries(
            Kind: SpcChartKind.Cusum,
            Key: "CUSUM",
            SampleCount: n,
            SubgroupSize: 1,
            CenterLine: 0,
            UpperControlLimit: h,
            LowerControlLimit: 0,
            HasEnoughSamples: n >= SpcThresholds.MinChartSamples,
            MinSamples: SpcThresholds.MinChartSamples,
            Points: points);
        return (series, violations);
    }

    // ── 趋势预警 ─────────────────────────────────────────────────────────────

    private static SpcTrendWarning? BuildTrendWarning(
        IReadOnlyList<Sample> samples,
        string itemKey,
        string unit,
        double? lsl,
        double? usl,
        SpcOptions opt,
        GroupKey key,
        string versionLabel)
    {
        // 「当前仍在规格范围内」需要规格限支撑；没有规格限的旧记录不生成此类预警。
        if (!lsl.HasValue || !usl.HasValue || usl.Value <= lsl.Value) return null;

        int n = samples.Count;
        if (n < opt.MinBaselineSamples + MinRecentForTrend) return null;

        int recentCount = Math.Min(opt.TrendRecentWindow, n - opt.MinBaselineSamples);
        if (recentCount < MinRecentForTrend) return null;

        int baselineCount = n - recentCount;
        if (baselineCount < opt.MinBaselineSamples) return null;

        double baselineMean = 0;
        for (int i = 0; i < baselineCount; i++) baselineMean += samples[i].Value;
        baselineMean /= baselineCount;

        double recentMean = 0;
        for (int i = baselineCount; i < n; i++) recentMean += samples[i].Value;
        recentMean /= recentCount;

        if (Math.Abs(baselineMean) < 1e-9) return null;

        double deltaPercent = (recentMean - baselineMean) / Math.Abs(baselineMean) * 100.0;
        if (Math.Abs(deltaPercent) < opt.TrendWarningPercent) return null;

        bool decreasing = deltaPercent < 0;

        // 「持续」漂移：近期窗口内至少 70% 的点位于基线均值同一侧，且拟合斜率方向一致。
        int agreeing = 0;
        for (int i = baselineCount; i < n; i++)
        {
            bool below = samples[i].Value < baselineMean;
            if (decreasing ? below : !below) agreeing++;
        }
        if (agreeing < Math.Ceiling(recentCount * TrendDirectionShare)) return null;

        double slope = RecentSlope(samples, baselineCount);
        if (decreasing ? slope >= 0 : slope <= 0) return null;

        // 「当前仍在规格范围内」：近期窗口所有点都在规格限内。
        bool stillInSpec = true;
        for (int i = baselineCount; i < n; i++)
        {
            double value = samples[i].Value;
            if (value < lsl.Value || value > usl.Value)
            {
                stillInSpec = false;
                break;
            }
        }
        if (!stillInSpec) return null;

        string actionKey = SuggestedActionKey(itemKey, decreasing);
        string message = string.Format(
            CultureInfo.InvariantCulture,
            "{0} {1} ({2}, {3}): last {4} mean {5:0.###}{6} vs baseline {7:0.###}{6}: {8:+0.0;-0.0}% ({9}); action {10}",
            key.ModelName,
            itemKey,
            key.Standard,
            versionLabel,
            recentCount,
            recentMean,
            unit,
            baselineMean,
            deltaPercent,
            stillInSpec ? "still within spec" : "outside spec",
            actionKey);

        return new SpcTrendWarning(
            ModelName: key.ModelName,
            Standard: key.Standard,
            SpecVersionKey: key.SpecKey,
            VersionLabel: versionLabel,
            ItemKey: itemKey,
            Unit: unit,
            WindowStart: samples[baselineCount].Time,
            WindowEndExclusive: samples[n - 1].Time.AddSeconds(1),
            RecentCount: recentCount,
            BaselineCount: baselineCount,
            TotalCount: n,
            RecentMean: Math.Round(recentMean, 4),
            BaselineMean: Math.Round(baselineMean, 4),
            DeltaPercent: Math.Round(deltaPercent, 2),
            Lsl: lsl,
            Usl: usl,
            StillInSpec: stillInSpec,
            IsDecreasing: decreasing,
            SuggestedActionKey: actionKey,
            Message: message);
    }

    private static double RecentSlope(IReadOnlyList<Sample> samples, int start)
    {
        int count = samples.Count - start;
        double meanX = (count - 1) / 2.0;
        double meanY = 0;
        for (int i = 0; i < count; i++) meanY += samples[start + i].Value;
        meanY /= count;

        double sxx = 0, sxy = 0;
        for (int i = 0; i < count; i++)
        {
            double dx = i - meanX;
            sxx += dx * dx;
            sxy += dx * (samples[start + i].Value - meanY);
        }
        return sxx > 1e-12 ? sxy / sxx : 0;
    }

    private static string SuggestedActionKey(string itemKey, bool decreasing) => itemKey switch
    {
        QualityStatisticsKeys.ItemVacuum => decreasing ? "QaSpcCauseVacuumDown" : "QaSpcCauseVacuumUp",
        QualityStatisticsKeys.ItemPower => decreasing ? "QaSpcCausePowerDown" : "QaSpcCausePowerUp",
        QualityStatisticsKeys.ItemFlow => decreasing ? "QaSpcCauseFlowDown" : "QaSpcCauseFlowUp",
        QualityStatisticsKeys.ItemCurrent => decreasing ? "QaSpcCauseCurrentDown" : "QaSpcCauseCurrentUp",
        _ => decreasing ? "QaSpcCauseGenericDown" : "QaSpcCauseGenericUp"
    };

    // ── 班次对比 ─────────────────────────────────────────────────────────────

    private static SpcShiftComparison BuildShifts(IReadOnlyList<Row> rows)
    {
        int startHour = QualityStatisticsService.DefaultShiftStartHour;
        int lengthHours = QualityStatisticsService.DefaultShiftLengthHours;
        int perDay = Math.Min(4, Math.Max(1, 24 / Math.Max(1, lengthHours)));

        var buckets = new ShiftBucket[perDay];
        for (int i = 0; i < perDay; i++) buckets[i] = new ShiftBucket();

        foreach (var row in rows)
        {
            int index = ShiftIndex(row.Record.AddTime, startHour, lengthHours, perDay);
            var bucket = buckets[index];
            bucket.Total++;
            if (IsOk(row.Record)) bucket.Ok++;
            foreach (string itemKey in QualityStatisticsKeys.ItemOrder)
            {
                if (!row.Items.TryGetValue(itemKey, out var item)) continue;
                bucket.AddItem(itemKey, item.Value);
            }
        }

        var shiftRows = new List<SpcShiftRow>(perDay);
        for (int i = 0; i < perDay; i++)
        {
            var bucket = buckets[i];
            var items = new List<SpcShiftItemStat>();
            foreach (string itemKey in QualityStatisticsKeys.ItemOrder)
            {
                if (!bucket.Items.TryGetValue(itemKey, out var stat) || stat.Count == 0) continue;
                items.Add(new SpcShiftItemStat(itemKey, stat.Count, Math.Round(stat.Sum / stat.Count, 4)));
            }
            shiftRows.Add(new SpcShiftRow(
                ShiftKey: i == 0 ? "Day" : i == 1 ? "Night" : "Shift" + (i + 1).ToString(CultureInfo.InvariantCulture),
                Total: bucket.Total,
                Ok: bucket.Ok,
                Ng: bucket.Total - bucket.Ok,
                Items: items));
        }

        var deltas = new List<SpcShiftDelta>();
        if (shiftRows.Count >= 2)
        {
            var day = shiftRows[0];
            var night = shiftRows[1];
            foreach (string itemKey in QualityStatisticsKeys.ItemOrder)
            {
                double? dayMean = day.Items.FirstOrDefault(x => x.ItemKey == itemKey)?.Mean;
                double? nightMean = night.Items.FirstOrDefault(x => x.ItemKey == itemKey)?.Mean;
                double? deltaPercentOfWidth = null;
                if (dayMean.HasValue && nightMean.HasValue)
                {
                    var limits = rows
                        .Select(x => x.Snapshot)
                        .FirstOrDefault(x => x != null);
                    if (limits != null && TryGetLimits(itemKey, limits, out double lo, out double hi) && hi > lo)
                        deltaPercentOfWidth = Math.Round((nightMean.Value - dayMean.Value) / (hi - lo) * 100.0, 1);
                }

                deltas.Add(new SpcShiftDelta(itemKey, dayMean, nightMean, deltaPercentOfWidth));
            }
        }

        return new SpcShiftComparison(shiftRows, deltas, startHour, lengthHours);
    }

    private static int ShiftIndex(DateTime time, int startHour, int lengthHours, int perDay)
    {
        var anchor = time.Date.AddHours(startHour);
        if (time < anchor) anchor = anchor.AddDays(-1);
        int slot = (int)Math.Floor((time - anchor).TotalHours / lengthHours);
        return ((slot % perDay) + perDay) % perDay;
    }

    // ── 相关性 ───────────────────────────────────────────────────────────────

    private static IReadOnlyList<SpcCorrelationRow> BuildCorrelations(IReadOnlyList<Row> rows)
    {
        var pairs = new (string A, string B)[]
        {
            (QualityStatisticsKeys.ItemPower, QualityStatisticsKeys.ItemVacuum),
            (QualityStatisticsKeys.ItemPower, QualityStatisticsKeys.ItemFlow),
            (QualityStatisticsKeys.ItemVacuum, QualityStatisticsKeys.ItemFlow),
            (QualityStatisticsKeys.ItemPower, QualityStatisticsKeys.ItemCurrent)
        };

        var result = new List<SpcCorrelationRow>(pairs.Length);
        foreach (var (itemA, itemB) in pairs)
        {
            var xs = new List<double>(rows.Count);
            var ys = new List<double>(rows.Count);
            foreach (var row in rows)
            {
                if (row.Items.TryGetValue(itemA, out var a) && row.Items.TryGetValue(itemB, out var b))
                {
                    xs.Add(a.Value);
                    ys.Add(b.Value);
                }
            }

            double? r = xs.Count >= 3 ? Pearson(xs, ys) : null;
            double? p = r.HasValue ? FisherPValue(r.Value, xs.Count) : null;
            result.Add(new SpcCorrelationRow(
                ItemA: itemA,
                ItemB: itemB,
                SampleCount: xs.Count,
                PearsonR: r.HasValue ? Math.Round(r.Value, 3) : null,
                PValue: p.HasValue ? Math.Round(p.Value, 4) : null,
                HasEnoughSamples: xs.Count >= SpcThresholds.MinCorrelationSamples,
                MinSamples: SpcThresholds.MinCorrelationSamples));
        }

        return result;
    }

    private static double? Pearson(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        int n = xs.Count;
        if (n < 3 || ys.Count != n) return null;

        double meanX = xs.Average(), meanY = ys.Average();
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
        return Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1, 1);
    }

    private static double? FisherPValue(double r, int n)
    {
        if (n < 4) return null;
        double clipped = Math.Clamp(r, -0.999999, 0.999999);
        double z = Math.Atanh(clipped) * Math.Sqrt(n - 3);
        return Math.Clamp(2 * (1 - NormalCdf(Math.Abs(z))), 0, 1);
    }

    // ── 分组 NG Pareto ───────────────────────────────────────────────────────

    private static (int NgCount, IReadOnlyList<SpcParetoRow> Pareto) BuildNgPareto(IReadOnlyList<Row> rows)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int ngCount = 0, occurrences = 0;

        foreach (var row in rows)
        {
            if (IsOk(row.Record)) continue;
            ngCount++;

            var failed = row.Items.Values
                .Where(x => x.Status == JudgementStatus.Ng)
                .Select(x => x.Key)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (failed.Count == 0)
            {
                counts[QualityStatisticsKeys.UnknownReason] = counts.GetValueOrDefault(QualityStatisticsKeys.UnknownReason) + 1;
                occurrences++;
                continue;
            }
            foreach (string key in failed)
            {
                counts[key] = counts.GetValueOrDefault(key) + 1;
                occurrences++;
            }
        }

        var result = new List<SpcParetoRow>();
        int running = 0;
        foreach (var pair in counts
                     .OrderByDescending(x => x.Value)
                     .ThenBy(x => x.Key, StringComparer.Ordinal))
        {
            running += pair.Value;
            result.Add(new SpcParetoRow(
                pair.Key,
                pair.Value,
                occurrences > 0 ? Math.Round(pair.Value * 100.0 / occurrences, 1) : 0,
                occurrences > 0 ? Math.Round(running * 100.0 / occurrences, 1) : 0));
        }
        return (ngCount, result);
    }

    // ── 公共辅助 ─────────────────────────────────────────────────────────────

    private static bool TryGetLimits(string itemKey, SpecSnapshot snapshot, out double lsl, out double usl)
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

    private static string UnitFor(string itemKey, SpecSnapshot? snapshot) => itemKey switch
    {
        QualityStatisticsKeys.ItemFlow => snapshot?.FlowUnit ?? "L/s",
        QualityStatisticsKeys.ItemPower or QualityStatisticsKeys.ItemP2 => "W",
        QualityStatisticsKeys.ItemCurrent => "A",
        QualityStatisticsKeys.ItemEfficiency => "%",
        QualityStatisticsKeys.ItemVacuum => snapshot != null
            ? TestStandardCatalog.VacuumUnitLabel(TestStandardCatalog.Parse(snapshot.Standard))
            : "kPa",
        _ => string.Empty
    };

    private static SpcOptions Normalize(SpcOptions? options)
    {
        options ??= SpcOptions.Default;
        return options with
        {
            SubgroupSize = Math.Clamp(options.SubgroupSize, 2, 10),
            EwmaLambda = options.EwmaLambda is >= 0.05 and <= 0.5 ? options.EwmaLambda : SpcThresholds.DefaultEwmaLambda,
            EwmaL = options.EwmaL is >= 2 and <= 4 ? options.EwmaL : SpcThresholds.DefaultEwmaL,
            CusumK = options.CusumK is >= 0.1 and <= 1.0 ? options.CusumK : SpcThresholds.DefaultCusumK,
            CusumH = options.CusumH is >= 2 and <= 8 ? options.CusumH : SpcThresholds.DefaultCusumH,
            TrendWarningPercent = options.TrendWarningPercent is >= 0.5 and <= 50
                ? options.TrendWarningPercent
                : SpcThresholds.DefaultTrendWarningPercent,
            TrendRecentWindow = Math.Clamp(options.TrendRecentWindow, 10, 200),
            MinBaselineSamples = Math.Clamp(options.MinBaselineSamples, 10, 200)
        };
    }

    // ── 内部数据类型 ─────────────────────────────────────────────────────────

    private sealed record Row(
        TestRecord Record,
        SpecSnapshot? Snapshot,
        IReadOnlyDictionary<string, MeasuredItem> Items,
        string Standard,
        string SpecKey);

    private sealed record GroupKey(string ModelName, string Standard, string SpecKey);

    private readonly record struct Sample(DateTime Time, string RecId, double Value);

    private readonly record struct SubgroupRepresentative(
        DateTime Time,
        string RecId,
        IReadOnlyList<string> RecordIds);

    private sealed class ShiftBucket
    {
        public int Total { get; set; }
        public int Ok { get; set; }
        public Dictionary<string, (int Count, double Sum)> Items { get; } = new(StringComparer.Ordinal);

        public void AddItem(string key, double value)
        {
            var current = Items.GetValueOrDefault(key);
            Items[key] = (current.Count + 1, current.Sum + value);
        }
    }
}
