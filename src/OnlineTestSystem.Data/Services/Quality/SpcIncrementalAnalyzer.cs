using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

using static OnlineTestSystem.Data.Services.QualityAnalysisShared;

namespace OnlineTestSystem.Data.Services;

/// <summary>SPC 判异候选（与落库阶段解耦的不可变结果）。</summary>
public sealed record SpcAlertCandidate(
    QualityAlertKind Kind,
    QualityAlertSeverity Severity,
    string ModelName,
    string ItemKey,
    string Unit,
    string RuleKey,
    double? Value,
    double? CenterLine,
    double? Ucl,
    double? Lcl,
    int SampleCount,
    int ViolationCount,
    DateTime WindowStart,
    DateTime WindowEnd,
    string Message);

public sealed record SpcAnalysisOutcome(
    IReadOnlyList<SpcAlertCandidate> Candidates,
    bool Rebuilt,
    int RowsLoaded,
    int WindowRecordCount);

/// <summary>
/// SPC 增量分析与完整分布评估。
/// 窗口状态保存完整七天轻量投影（而非截断最近 N 条），每次只把新记录并入状态，
/// 再以与全量算法完全相同的分组/控制线/判异逻辑得到候选，保证增量与全量结果一致。
/// </summary>
public sealed class SpcIncrementalAnalyzer
{
    /// <summary>移动极差法常数：MRbar / d2，d2(2) = 1.128。</summary>
    private const double MovingRangeConstant = 1.128;

    /// <summary>移动极差图的上控制限系数：D4(2) = 3.267。</summary>
    private const double MovingRangeD4 = 3.267;

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly SpcRebuildService _rebuilder;
    private readonly SpcStateStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SpcIncrementalAnalyzer(
        IDbContextFactory<AppDbContext> factory,
        SpcStateStore? stateStore = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _rebuilder = new SpcRebuildService(factory);
        _store = stateStore ?? new SpcStateStore();
    }

    public async Task<SpcAnalysisOutcome> AnalyzeAsync(
        AppDbContext db,
        QualityQuery query,
        AlertRuleSettings? settings = null,
        CancellationToken ct = default)
    {
        var normalized = Normalize(settings);
        string scopeKey = BuildScopeKey(query);
        string settingsKey = BuildSettingsKey(normalized);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var refreshed = await _rebuilder.RefreshAsync(
                db, _store, scopeKey, query, SpcRebuildService.CurrentAnalyzerVersion, settingsKey, ct)
                .ConfigureAwait(false);
            var candidates = BuildCandidates(refreshed.State.Records, normalized);
            return new SpcAnalysisOutcome(
                candidates,
                refreshed.Rebuilt,
                refreshed.RowsLoaded,
                refreshed.State.Records.Count);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SpcAnalysisOutcome> AnalyzeAsync(
        QualityQuery query,
        AlertRuleSettings? settings = null,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await AnalyzeAsync(db, query, settings, ct).ConfigureAwait(false);
    }

    internal static string BuildScopeKey(QualityQuery query)
    {
        string model = string.IsNullOrWhiteSpace(query.ModelName) ? string.Empty : query.ModelName;
        string line = query.LineNum?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        string standard = string.IsNullOrWhiteSpace(query.Standard) ? string.Empty : query.Standard.Trim();
        return string.Join('\u001F', model, line, standard);
    }

    internal static string BuildSettingsKey(AlertRuleSettings settings)
        => string.Join('\u001F',
            settings.MinSamples.ToString(CultureInfo.InvariantCulture),
            settings.SigmaLimit.ToString("R", CultureInfo.InvariantCulture),
            settings.RunLength.ToString(CultureInfo.InvariantCulture),
            settings.NgRunLength.ToString(CultureInfo.InvariantCulture));

    // ── 判定（与全量算法同源）─────────────────────────────────────────────

    public static List<SpcAlertCandidate> BuildCandidates(
        IReadOnlyList<SpcRecordProjection> records,
        AlertRuleSettings settings)
    {
        var candidates = new List<SpcAlertCandidate>();
        var formal = new List<SpcRecordProjection>(records.Count);
        foreach (var record in records)
            if (record.IsFormal) formal.Add(record);
        if (formal.Count == 0) return candidates;

        foreach (var modelGroup in formal
            .GroupBy(x => x.ModelName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = modelGroup.ToList();
            EnsureOrdered(ordered);

            // 同一区间内改过限值时，按规格版本分别建控制线，避免用一套控制线解释两批数据。
            foreach (var versionGroup in ordered
                .GroupBy(x => x.SpecVersionKey)
                .OrderBy(g => g.First().AddTime))
            {
                var versionRecords = versionGroup.ToList();
                var sample = versionRecords[0];
                var itemKeys = versionRecords
                    .Where(x => x.Items != null)
                    .SelectMany(x => x.Items!.Keys)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(ItemSortIndex)
                    .ThenBy(key => key, StringComparer.OrdinalIgnoreCase);
                foreach (var itemKey in itemKeys)
                {
                    var series = BuildSeries(versionRecords, itemKey);
                    if (series.Count < settings.MinSamples) continue;
                    candidates.AddRange(EvaluateSpc(modelGroup.Key, itemKey, series, sample, settings));
                }
            }

            var ng = EvaluateNgRun(modelGroup.Key, ordered, settings);
            if (ng != null) candidates.Add(ng);
        }

        return candidates;
    }

    private static void EnsureOrdered(List<SpcRecordProjection> records)
    {
        for (int i = 1; i < records.Count; i++)
        {
            if (SpcWindowState.Compare(records[i - 1], records[i]) > 0)
            {
                records.Sort(SpcWindowState.Compare);
                return;
            }
        }
    }

    private static List<SpcAlertCandidate> EvaluateSpc(
        string modelName,
        string itemKey,
        IReadOnlyList<(DateTime Time, double Value)> series,
        SpcRecordProjection sample,
        AlertRuleSettings settings)
    {
        var result = new List<SpcAlertCandidate>();
        var stats = ComputeStats(series, settings);
        if (!stats.HasSigma) return result; // 过程无波动信息，无法判定

        string unit = UnitFor(itemKey, sample);
        DateTime windowStart = series[0].Time;
        DateTime windowEnd = series[^1].Time;

        // R1：单点越过 ±3σ 控制限（与 ClassifyPoints 的越界判定完全一致）
        int beyondCount = 0, worstIndex = -1;
        double worstDeviation = 0;
        double sigmaLimit = settings.SigmaLimit * stats.Sigma;
        for (int i = 0; i < stats.N; i++)
        {
            if (!(Math.Abs(stats.Values[i] - stats.Center) > sigmaLimit)) continue;
            beyondCount++;
            double deviation = Math.Abs(stats.Values[i] - stats.Center);
            if (deviation > worstDeviation)
            {
                worstDeviation = deviation;
                worstIndex = i;
            }
        }
        if (beyondCount > 0 && worstIndex >= 0)
        {
            result.Add(new SpcAlertCandidate(
                Kind: QualityAlertKind.BeyondLimits,
                Severity: QualityAlertSeverity.Critical,
                ModelName: modelName,
                ItemKey: itemKey,
                Unit: unit,
                RuleKey: QualityAlertRules.BeyondLimits,
                Value: stats.Values[worstIndex],
                CenterLine: stats.Center,
                Ucl: stats.Ucl,
                Lcl: stats.Lcl,
                SampleCount: stats.N,
                ViolationCount: beyondCount,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Message: string.Format(CultureInfo.InvariantCulture,
                    "{0} beyond {1:0.##} sigma: {2:0.###} (CL {3:0.###}, UCL {4:0.###}, LCL {5:0.###}); {6}/{7} point(s)",
                    itemKey, settings.SigmaLimit, stats.Values[worstIndex], stats.Center, stats.Ucl, stats.Lcl, beyondCount, stats.N)));
        }

        // R2：连续多点位于中心线同一侧（过程均值发生移动）
        var (runLength, runEndIndex) = LongestRun(stats.Values, stats.Center);
        if (runLength >= settings.RunLength && runEndIndex >= 0)
        {
            result.Add(new SpcAlertCandidate(
                Kind: QualityAlertKind.ContinuousShift,
                Severity: QualityAlertSeverity.Warning,
                ModelName: modelName,
                ItemKey: itemKey,
                Unit: unit,
                RuleKey: QualityAlertRules.RunShift,
                Value: stats.Values[runEndIndex],
                CenterLine: stats.Center,
                Ucl: stats.Ucl,
                Lcl: stats.Lcl,
                SampleCount: stats.N,
                ViolationCount: runLength,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Message: string.Format(CultureInfo.InvariantCulture,
                    "{0}: {1} consecutive point(s) on one side of CL {2:0.###} (n={3})",
                    itemKey, runLength, stats.Center, stats.N)));
        }

        // R3：移动极差越过上控制限（过程波动变大）
        int mrViolations = 0;
        double maxMr = 0;
        foreach (double mr in stats.MovingRanges)
        {
            if (mr <= stats.MrUcl) continue;
            mrViolations++;
            if (mr > maxMr) maxMr = mr;
        }
        if (mrViolations > 0)
        {
            result.Add(new SpcAlertCandidate(
                Kind: QualityAlertKind.VolatilitySpike,
                Severity: QualityAlertSeverity.Warning,
                ModelName: modelName,
                ItemKey: itemKey,
                Unit: unit,
                RuleKey: QualityAlertRules.MovingRange,
                Value: maxMr,
                CenterLine: stats.Center,
                Ucl: stats.Ucl,
                Lcl: stats.Lcl,
                SampleCount: stats.N,
                ViolationCount: mrViolations,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Message: string.Format(CultureInfo.InvariantCulture,
                    "{0}: moving range {1:0.###} over MR UCL {2:0.###} (MRbar {3:0.###}); {4} occurrence(s)",
                    itemKey, maxMr, stats.MrUcl, stats.MrBar, mrViolations)));
        }

        return result;
    }

    private static SpcAlertCandidate? EvaluateNgRun(
        string modelName,
        IReadOnlyList<SpcRecordProjection> ordered,
        AlertRuleSettings settings)
    {
        int run = 0, runStart = -1;
        int bestRun = 0, bestStart = -1, bestEnd = -1;

        for (int i = 0; i < ordered.Count; i++)
        {
            if (!ordered[i].IsOk)
            {
                if (run == 0) runStart = i;
                run++;
                if (run > bestRun)
                {
                    bestRun = run;
                    bestStart = runStart;
                    bestEnd = i;
                }
            }
            else
            {
                run = 0;
                runStart = -1;
            }
        }

        if (bestRun < settings.NgRunLength || bestStart < 0) return null;

        var endTime = ordered[bestEnd].AddTime;
        return new SpcAlertCandidate(
            Kind: QualityAlertKind.NgSpike,
            Severity: QualityAlertSeverity.Critical,
            ModelName: modelName,
            ItemKey: string.Empty,
            Unit: string.Empty,
            RuleKey: QualityAlertRules.NgRun,
            Value: bestRun,
            CenterLine: null,
            Ucl: null,
            Lcl: null,
            SampleCount: ordered.Count,
            ViolationCount: bestRun,
            WindowStart: ordered[bestStart].AddTime,
            WindowEnd: endTime,
            Message: string.Format(CultureInfo.InvariantCulture,
                "{0} consecutive NG unit(s), last at {1:yyyy-MM-dd HH:mm}",
                bestRun, endTime));
    }

    // ── 统计与判异（同时供控制图使用）──────────────────────────────────────

    internal sealed record SpcStats(
        int N,
        double Center,
        double MrBar,
        double Sigma,
        double Ucl,
        double Lcl,
        double MrUcl,
        double[] Values,
        double[] MovingRanges)
    {
        public bool HasSigma => Sigma > 1e-9;
    }

    internal static SpcStats ComputeStats(
        IReadOnlyList<(DateTime Time, double Value)> series,
        AlertRuleSettings settings)
    {
        int n = series.Count;
        var values = new double[n];
        for (int i = 0; i < n; i++) values[i] = series[i].Value;

        double sum = 0;
        for (int i = 0; i < n; i++) sum += values[i];
        double center = n > 0 ? sum / n : 0;

        var movingRanges = new double[Math.Max(0, n - 1)];
        double mrSum = 0;
        for (int i = 1; i < n; i++)
        {
            movingRanges[i - 1] = Math.Abs(values[i] - values[i - 1]);
            mrSum += movingRanges[i - 1];
        }

        double mrBar = movingRanges.Length > 0 ? mrSum / movingRanges.Length : 0;
        double sigma = mrBar > 0 ? mrBar / MovingRangeConstant : 0;

        return new SpcStats(
            N: n,
            Center: center,
            MrBar: mrBar,
            Sigma: sigma,
            Ucl: center + settings.SigmaLimit * sigma,
            Lcl: center - settings.SigmaLimit * sigma,
            MrUcl: MovingRangeD4 * mrBar,
            Values: values,
            MovingRanges: movingRanges);
    }

    internal static string[] ClassifyPoints(SpcStats stats, AlertRuleSettings settings)
    {
        var rules = new string[stats.N];

        // 单点越界
        for (int i = 0; i < stats.N; i++)
            if (Math.Abs(stats.Values[i] - stats.Center) > settings.SigmaLimit * stats.Sigma)
                rules[i] = QualityAlertRules.BeyondLimits;

        // 连续同侧
        int run = 0, runStart = -1;
        for (int i = 0; i < stats.N; i++)
        {
            bool counted = stats.Values[i] > stats.Center || stats.Values[i] < stats.Center;
            if (!counted)
            {
                FlushRun(rules, runStart, run, settings);
                run = 0;
                runStart = -1;
                continue;
            }

            bool continues = run > 0 && (stats.Values[i] > stats.Center) == (stats.Values[i - 1] > stats.Center);
            if (continues)
            {
                run++;
            }
            else
            {
                FlushRun(rules, runStart, run, settings);
                run = 1;
                runStart = i;
            }
        }
        FlushRun(rules, runStart, run, settings);

        // 移动极差越界
        for (int i = 1; i < stats.N; i++)
            if (stats.MovingRanges[i - 1] > stats.MrUcl && string.IsNullOrEmpty(rules[i]))
                rules[i] = QualityAlertRules.MovingRange;

        return rules;
    }

    private static void FlushRun(string[] rules, int start, int length, AlertRuleSettings settings)
    {
        if (length < settings.RunLength || start < 0) return;
        for (int k = start; k < start + length; k++)
            if (string.IsNullOrEmpty(rules[k])) rules[k] = QualityAlertRules.RunShift;
    }

    private static (int Length, int EndIndex) LongestRun(IReadOnlyList<double> values, double center)
    {
        int bestLength = 0, bestEnd = -1, run = 0, end = -1;
        for (int i = 0; i < values.Count; i++)
        {
            bool counted = values[i] > center || values[i] < center;
            if (!counted)
            {
                run = 0;
                end = -1;
                continue;
            }

            run = run > 0 && (values[i] > center) == (values[end] > center) ? run + 1 : 1;
            end = i;
            if (run > bestLength)
            {
                bestLength = run;
                bestEnd = i;
            }
        }
        return (bestLength, bestEnd);
    }

    private static int ItemSortIndex(string key)
    {
        int index = Array.FindIndex(
            QualityStatisticsKeys.ItemOrder,
            k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : int.MaxValue;
    }

    internal static List<(DateTime Time, double Value)> BuildSeries(
        IReadOnlyList<SpcRecordProjection> records,
        string itemKey)
    {
        var series = new List<(DateTime, double)>(records.Count);
        foreach (var record in records)
        {
            if (!record.TryGetItemValue(itemKey, out double value)) continue;
            series.Add((record.AddTime, value));
        }
        return series;
    }

    internal static string UnitFor(string itemKey, SpcRecordProjection sample) => itemKey switch
    {
        QualityStatisticsKeys.ItemFlow or QualityStatisticsKeys.ItemVacQ => sample.FlowUnit,
        QualityStatisticsKeys.ItemVacuum or QualityStatisticsKeys.ItemOpenVacuum => sample.VacuumUnit,
        QualityStatisticsKeys.ItemPower or QualityStatisticsKeys.ItemP2
            or QualityStatisticsKeys.ItemOpenP2 or QualityStatisticsKeys.ItemVacPower
            or QualityStatisticsKeys.ItemVacP2 => "W",
        QualityStatisticsKeys.ItemCurrent or QualityStatisticsKeys.ItemVacCurrent => "A",
        QualityStatisticsKeys.ItemEfficiency or QualityStatisticsKeys.ItemOpenEta
            or QualityStatisticsKeys.ItemVacEta => "%",
        QualityStatisticsKeys.ItemAirWatts => "AW",
        _ => string.Empty
    };

    public static AlertRuleSettings Normalize(AlertRuleSettings? settings)
    {
        settings ??= AlertRuleSettings.Default;
        return settings with
        {
            MinSamples = Math.Clamp(settings.MinSamples, 4, 200),
            SigmaLimit = settings.SigmaLimit is > 0 and <= 6 ? settings.SigmaLimit : 3.0,
            RunLength = Math.Clamp(settings.RunLength, 4, 20),
            NgRunLength = Math.Clamp(settings.NgRunLength, 2, 20)
        };
    }
}
