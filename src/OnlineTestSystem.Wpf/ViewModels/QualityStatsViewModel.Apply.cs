using System.Globalization;
using System.Windows;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的数据映射部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// </summary>
public sealed partial class QualityStatsViewModel
{
    /// <summary>
    /// 把完整统计结果铺到界面集合里。单独公开是为了让页面测试不落库也能验证展示逻辑。
    /// <para>
    /// 统一走分层加载的同一组 Apply* 映射方法，不再另写一套字段公式，
    /// 避免"完整结果直接铺"与"分层到达"两条路径口径漂移。
    /// </para>
    /// </summary>
    public void ApplySummary(QualitySummary summary)
    {
        ApplyOverview(new QualityOverview(
            From: summary.From,
            To: summary.To,
            ModelName: summary.ModelName,
            LineNum: summary.LineNum,
            GroupBy: summary.GroupBy,
            Standard: summary.Standard,
            ShiftStartHour: summary.ShiftStartHour,
            ShiftLengthHours: summary.ShiftLengthHours,
            Total: summary.Total,
            Ok: summary.Ok,
            Ng: summary.Ng));
        ApplyTrend(new QualityTrendData(
            summary.Buckets, summary.TrendDeltaPoints, summary.Total, summary.Ok, summary.Ng));
        ApplyNgAnalysis(new QualityNgAnalysis(
            summary.NgReasons, summary.NgOccurrences, summary.NgWithoutReason, summary.Takt));
        ApplyCapabilityLayer(summary.Capability);
        ApplyDataHealthLayer(summary.DataHealth);
        ApplyComparisonLayer(summary.Comparisons);

        // 结论要最后算：它读 NgReasons / Capability / Comparisons，前面铺完才拿得到完整数据。
        RefreshConclusion();
    }

    /// <summary>区间良率是否低于目标：概览层与分桶层共用同一判定，避免两处公式漂移。</summary>
    private void UpdateYieldBelowTarget()
        => YieldBelowTarget = _summary?.HasData == true && _summary.YieldPercent < TargetYield;

    private void ApplyTakt(TaktStats takt)
    {
        if (takt.SampleCount == 0)
        {
            TaktAverageText = "—";
            TaktAverageCompactText = "—";
            // 没有节拍数据时副文本留空，避免主副两行都挂一个「—」
            TaktMedianText = string.Empty;
            TaktP95Text = string.Empty;
            UnitsPerHourText = "—";
            IdleText = Loc.T("QaTaktNoData", "At least two tests are needed to compute takt time.");
            return;
        }

        TaktAverageText = FormatSeconds(takt.AverageSeconds);
        TaktAverageCompactText = FormatSecondsCompact(takt.AverageSeconds);
        TaktP95Text = FormatSeconds(takt.P95Seconds);
        TaktMedianText = Loc.F("QaTaktMedianP95", "Median {0} · P95 {1}",
            FormatSeconds(takt.MedianSeconds), TaktP95Text);
        UnitsPerHourText = takt.UnitsPerHour.ToString("0.0", CultureInfo.InvariantCulture);
        IdleText = takt.IdleCount == 0
            ? Loc.F("QaIdleNone", "No line stop over {0} min · {1} interval(s) sampled",
                (int)Math.Round(QualityStatisticsService.DefaultIdleThresholdSeconds / 60), takt.SampleCount)
            : Loc.F("QaIdle", "{0} line stop(s), {1} in total · {2} interval(s) sampled",
                takt.IdleCount, FormatSeconds(takt.IdleSeconds), takt.SampleCount);
    }

    /// <summary>空态一键动作文案：受机型筛选影响时提示清除筛选，否则提示扩大日期范围。</summary>
    private void RefreshEmptyActionText(string? modelName)
        => EmptyActionText = string.IsNullOrWhiteSpace(modelName)
            ? Loc.T("QaEmptyActionWiden", "View last 30 days")
            : Loc.T("QaEmptyActionClearModel", "Clear model filter");

    private void ApplyBuckets(QualitySummary summary)
    {
        Buckets.Clear();
        double targetYield = TargetYield;
        // 柱长按 [floor, 100] 刻度放大，避免 95%~99.8% 的桶看起来都接近满格；
        // 低于目标仍用红色标识，并在副行直接标出与目标的差值。
        double floor = Math.Min(90, Math.Max(0, targetYield - 2));
        double span = Math.Max(0.001, 100 - floor);
        string pointUnit = " " + Loc.T("QaUnitPoint", "pt");
        BucketScaleHint = Loc.F(
            "QaTrendScaleHint",
            "Bars zoom to {0:0.#}–100%; red marks below the {1:0.0}% target.",
            floor, targetYield);
        foreach (var bucket in summary.Buckets)
        {
            double ratio = Math.Clamp((bucket.YieldPercent - floor) / span, 0, 1);
            Buckets.Add(new QualityBucketItem
            {
                Start = bucket.Start,
                End = bucket.End,
                ModelName = summary.ModelName
                    ?? (summary.GroupBy == QualityGroupBy.Model ? bucket.Key : null),
                Label = bucket.Label,
                CountText = Loc.F("QaBucketCount", "{0} pcs · OK {1} · NG {2}", bucket.Total, bucket.Ok, bucket.Ng),
                DeltaText = bucket.Total > 0
                    ? Loc.F("QaBucketDelta", "{0} vs target",
                        FormatSignedDelta(
                            Math.Round(bucket.YieldPercent - targetYield, 1),
                            "+0.0;-0.0;0.0",
                            pointUnit))
                    : string.Empty,
                YieldText = bucket.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                NgText = bucket.Ng > 0
                    ? Loc.F("QaBucketNg", "NG {0}", bucket.Ng)
                    : string.Empty,
                BarWidth = new GridLength(Math.Max(0.001, ratio), GridUnitType.Star),
                RestWidth = new GridLength(Math.Max(0.001, 1 - ratio), GridUnitType.Star),
                BelowTarget = bucket.Total > 0 && bucket.YieldPercent < targetYield
            });
        }

        BucketCountText = Loc.F("QaBucketCount2", "{0} group(s)", summary.Buckets.Count);
        HasSingleBucket = summary.Buckets.Count == 1;
        SingleBucket = HasSingleBucket ? Buckets[0] : null;
        // 目标良率改变时会只重算 Buckets，因此两个「低于目标」标志都在这里更新
        UpdateYieldBelowTarget();
        if (HasSingleBucket)
        {
            var bucket = summary.Buckets[0];
            SingleBucketYieldText = bucket.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            SingleBucketYieldBelowTarget = bucket.Total > 0 && bucket.YieldPercent < targetYield;
            SingleBucketMetaText = Loc.F("QaSingleBucketMeta", "{0} · {1} pcs tested", bucket.Label, bucket.Total);
            SingleBucketNgText = bucket.Ng > 0
                ? Loc.F("QaSingleBucketNg", "{0} NG · target {1:0.0}%", bucket.Ng, targetYield)
                : Loc.F("QaSingleBucketOk", "All units within limits · target {0:0.0}%", targetYield);
        }
        else
        {
            SingleBucket = null;
            SingleBucketYieldText = string.Empty;
            SingleBucketYieldBelowTarget = false;
            SingleBucketMetaText = string.Empty;
            SingleBucketNgText = string.Empty;
        }
    }

    private void ApplyNgReasons(QualitySummary summary)
    {
        NgReasons.Clear();
        int max = summary.NgReasons.Count > 0 ? summary.NgReasons.Max(x => x.Count) : 0;

        foreach (var reason in summary.NgReasons)
        {
            double ratio = max > 0 ? reason.Count / (double)max : 0;
            NgReasons.Add(new NgReasonItemView
            {
                Key = reason.Key,
                Label = ItemLabel(reason.Key),
                CountText = reason.Count.ToString(CultureInfo.InvariantCulture),
                PercentText = reason.Percent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                CumulativeText = reason.CumulativePercent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                BarWidth = new GridLength(Math.Max(0.001, ratio), GridUnitType.Star),
                RestWidth = new GridLength(Math.Max(0.001, 1 - ratio), GridUnitType.Star)
            });
        }

        NgReasonCountText = Loc.F("QaNgReasonCount", "{0} cause(s)", summary.NgReasons.Count);
    }

    private void ApplyCapability(QualitySummary summary)
    {
        Capability.Clear();
        // 能力判级跟随目标 Cpk（下限 1.00 已由归一化保证）：
        // ≥ 目标值判能力充足，≥ 1.00 判临界/关注，< 1.00 判能力不足。
        double targetCpk = TargetCpk;
        foreach (var row in summary.Capability)
        {
            double? index = row.Cpk ?? row.Ppk;
            var item = new CapabilityItemView
            {
                ModelName = row.ModelName,
                SpecText = row.SpecFrom is { } specFrom
                    ? Loc.F("QaSpecFrom", "From {0:MM-dd HH:mm}", specFrom)
                    : string.Empty,
                ItemKey = row.ItemKey,
                ItemLabel = ItemLabel(row.ItemKey),
                CountText = row.Count.ToString(CultureInfo.InvariantCulture),
                MeanText = $"{row.Mean.ToString("0.###", CultureInfo.InvariantCulture)} {row.Unit}".TrimEnd(),
                LimitsText = FormatLimits(row),
                CpText = FormatIndex(row.Cp),
                CpkText = FormatIndex(row.Cpk),
                PpText = FormatIndex(row.Pp),
                PpkText = FormatIndex(row.Ppk),
                CpkTooltip = FormatCiTooltip(Loc.T("QaCapCpkCiTip", "Cpk 95% confidence interval: {0}"), row.CpkLower, row.CpkUpper),
                PpkTooltip = FormatCiTooltip(Loc.T("QaCapPpkCiTip", "Ppk 95% confidence interval: {0}"), row.PpkLower, row.PpkUpper),
                HasNonNormalNote = row.NonNormalPpk.HasValue,
                NonNormalTipText = row.NonNormalPpk.HasValue
                    ? Loc.F("QaCapNonNormalTip",
                        "Anderson-Darling indicates significant non-normality; normal Cpk/Ppk are for reference only. Percentile Ppk = {0}",
                        FormatIndex(row.NonNormalPpk))
                    : string.Empty,
                SampleWarning = !row.EnoughSamples,
                SampleWarningText = row.EnoughSamples
                    ? string.Empty
                    : Loc.F("QaSampleWarn", "Only {0} samples; {1}+ recommended",
                        row.Count, QualityStatisticsService.RecommendedCapabilitySamples),
                SpecVersionKey = row.SpecVersionKey
            };

            if (index == null)
            {
                item.StatusText = Loc.T("QaCapUnknown", "—");
            }
            else if (index >= targetCpk)
            {
                item.IsCapable = true;
                item.StatusText = Loc.T("QaCapGood", "Capable");
            }
            else if (index >= 1.0)
            {
                item.IsMarginal = true;
                item.StatusText = Loc.T("QaCapMarginal", "Marginal");
            }
            else
            {
                item.IsInsufficient = true;
                item.StatusText = Loc.T("QaCapBad", "Insufficient");
            }

            Capability.Add(item);
        }

        CapabilityCountText = Loc.F("QaCapabilityCount", "{0} item(s)", summary.Capability.Count);
        HasCapability = Capability.Count > 0;
    }

    private static string FormatLimits(CapabilityRow row)
    {
        if (row.HasLimits)
            return $"{row.Lsl:0.###} ~ {row.Usl:0.###} {row.Unit}".TrimEnd();
        if (row.HasUpperLimit)
            return $"≤ {row.Usl:0.###} {row.Unit}".TrimEnd();
        if (row.HasLowerLimit)
            return $"≥ {row.Lsl:0.###} {row.Unit}".TrimEnd();
        return "—";
    }

    private static string FormatCiTooltip(string template, double? lower, double? upper)
    {
        if (!lower.HasValue || !upper.HasValue) return string.Empty;
        string range = $"{lower.Value.ToString("0.000", CultureInfo.InvariantCulture)} ~ {upper.Value.ToString("0.000", CultureInfo.InvariantCulture)}";
        return template.Contains("{0}") ? string.Format(CultureInfo.InvariantCulture, template, range) : template;
    }

    private void ApplyDataHealth(QualityDataHealth health)
    {
        DataHealthMetrics.Clear();
        HasDataHealth = health.HasData;
        DataHealthHealthy = health.Status == QualityDataHealthStatus.Healthy;
        DataHealthWatch = health.Status == QualityDataHealthStatus.Watch;
        DataHealthCritical = health.Status == QualityDataHealthStatus.Critical;

        if (!health.HasData)
        {
            DataHealthScoreText = "—";
            DataHealthStatusText = Loc.T("QaDataHealthNoData", "No records");
            DataHealthSummaryText = string.Empty;
            return;
        }

        DataHealthScoreText = PercentText(health.ScorePercent);
        DataHealthStatusText = health.Status switch
        {
            QualityDataHealthStatus.Healthy => Loc.T("QaDataHealthHealthy", "Healthy"),
            QualityDataHealthStatus.Critical => Loc.T("QaDataHealthCritical", "Critical"),
            _ => Loc.T("QaDataHealthWatch", "Needs attention")
        };
        DataHealthSummaryText = Loc.F(
            "QaDataHealthSummary",
            "{0} record(s) checked · highlighted items are below the {1:0}% readiness threshold.",
            health.TotalRecords,
            QualityDataHealth.HealthyThresholdPercent);

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthTraceability", "SN traceability"),
            ValueText = PercentText(health.TraceabilityPercent),
            DetailText = Loc.F(
                "QaDataHealthTraceabilityDetail",
                "{0} of {1} traceable · {2} untraceable",
                health.TraceableRecords,
                health.TotalRecords,
                health.UntraceableRecords),
            NeedsAttention = health.TraceabilityPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthSnapshot", "Specification snapshot"),
            ValueText = PercentText(health.SnapshotPercent),
            DetailText = Loc.F(
                "QaDataHealthSnapshotDetail",
                "{0} valid · {1} missing · {2} invalid",
                health.ValidSnapshotRecords,
                health.MissingSnapshotRecords,
                health.InvalidSnapshotRecords),
            NeedsAttention = health.SnapshotPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthEnvironment", "Environment data"),
            ValueText = PercentText(health.EnvironmentPercent),
            DetailText = Loc.F(
                "QaDataHealthEnvironmentDetail",
                "{0} usable · {1} excluded",
                health.UsableEnvironmentRecords,
                health.ExcludedEnvironmentRecords),
            NeedsAttention = health.EnvironmentPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthNgLocation", "NG cause location"),
            ValueText = PercentText(health.NgLocationPercent),
            DetailText = health.NgRecords == 0
                ? Loc.T("QaDataHealthNoNgRecords", "No NG records in this range")
                : Loc.F(
                    "QaDataHealthNgLocationDetail",
                    "{0} located · {1} unidentified",
                    health.LocatedNgRecords,
                    health.UnlocatedNgRecords),
            NeedsAttention = health.NgLocationPercent < QualityDataHealth.HealthyThresholdPercent
        });

        DataHealthMetrics.Add(new QualityDataHealthMetricItem
        {
            Label = Loc.T("QaDataHealthCapabilitySamples", "Capability samples"),
            ValueText = PercentText(health.CapabilitySamplePercent),
            DetailText = health.CapabilitySeries == 0
                ? Loc.T("QaDataHealthNoCapabilitySeries", "No analyzable capability series")
                : Loc.F(
                    "QaDataHealthCapabilityDetail",
                    "{0} of {1} series have 30+ samples",
                    health.SufficientCapabilitySeries,
                    health.CapabilitySeries),
            NeedsAttention = health.CapabilitySeries == 0 || health.InsufficientCapabilitySeries > 0
        });
    }

    private void ApplyComparisons(QualityComparisonSummary comparisons)
    {
        Comparisons.Clear();
        ComparisonNote = Loc.T(
            "QaCompareNote",
            "Delta = current period minus the comparison; positive yield/Cpk and shorter takt are better.");

        var summary = _summary;
        HasComparisons = summary?.HasData == true;
        if (summary == null || !summary.HasData) return;

        var current = comparisons.Current.HasData
            ? comparisons.Current
            : BuildCurrentPeriodMetrics(summary);

        int rangeDays = (summary.To.Date - summary.From.Date).Days + 1;
        var previousFrom = summary.From.Date.AddDays(-rangeDays);
        var previousTo = summary.From.Date.AddDays(-1);
        var yearAgoFrom = summary.From.Date.AddYears(-1);
        var yearAgoTo = summary.To.Date.AddYears(-1);

        Comparisons.Add(CreateComparisonItem(
            Loc.T("QaComparePrevious", "Period over period"),
            FormatComparisonRange(comparisons.Previous, previousFrom, previousTo),
            current,
            comparisons.Previous.HasData,
            comparisons.Previous.Total,
            comparisons.Previous.HasData ? comparisons.Previous.YieldPercent : null,
            comparisons.Previous.WorstCpk,
            comparisons.Previous.AverageTaktSeconds,
            isBenchmark: false));

        Comparisons.Add(CreateComparisonItem(
            Loc.T("QaCompareYearAgo", "Year over year"),
            FormatComparisonRange(comparisons.YearAgo, yearAgoFrom, yearAgoTo),
            current,
            comparisons.YearAgo.HasData,
            comparisons.YearAgo.Total,
            comparisons.YearAgo.HasData ? comparisons.YearAgo.YieldPercent : null,
            comparisons.YearAgo.WorstCpk,
            comparisons.YearAgo.AverageTaktSeconds,
            isBenchmark: false));

        Comparisons.Add(CreateComparisonItem(
            Loc.T("QaCompareBenchmark", "Target benchmark"),
            Loc.F(
                "QaCompareBenchmarkRange",
                "Target yield {0:0.0}% · Cpk {1:0.00}",
                Math.Clamp(TargetYield, 0, 100),
                Math.Max(0, TargetCpk)),
            current,
            hasPeriodData: true,
            total: 0,
            yield: Math.Clamp(TargetYield, 0, 100),
            cpk: Math.Max(0, TargetCpk),
            averageTaktSeconds: null,
            isBenchmark: true));
    }

    private static QualityPeriodMetrics BuildCurrentPeriodMetrics(QualitySummary summary)
    {
        double? worstCpk = null;
        foreach (var row in summary.Capability)
        {
            double? index = row.Cpk ?? row.Ppk;
            if (!index.HasValue) continue;
            if (!worstCpk.HasValue || index.Value < worstCpk.Value)
                worstCpk = index.Value;
        }

        return new QualityPeriodMetrics(
            summary.From,
            summary.To,
            summary.Total,
            summary.Ok,
            summary.Ng,
            worstCpk,
            summary.Takt.SampleCount > 0 ? summary.Takt.AverageSeconds : null,
            summary.Capability.Count);
    }

    private static QualityComparisonItemView CreateComparisonItem(
        string title,
        string range,
        QualityPeriodMetrics current,
        bool hasPeriodData,
        int total,
        double? yield,
        double? cpk,
        double? averageTaktSeconds,
        bool isBenchmark)
    {
        double? yieldDelta = hasPeriodData && yield.HasValue
            ? Math.Round(current.YieldPercent - yield.Value, 1)
            : null;
        double? cpkDelta = cpk.HasValue && current.WorstCpk.HasValue
            ? Math.Round(current.WorstCpk.Value - cpk.Value, 3)
            : null;
        double? taktDelta = averageTaktSeconds.HasValue && current.AverageTaktSeconds.HasValue
            ? Math.Round(current.AverageTaktSeconds.Value - averageTaktSeconds.Value, 1)
            : null;

        return new QualityComparisonItemView
        {
            TitleText = title,
            RangeText = range,
            TotalText = isBenchmark || !hasPeriodData
                ? "—"
                : total.ToString(CultureInfo.InvariantCulture),
            YieldText = yield.HasValue
                ? PercentText(yield.Value)
                : "—",
            YieldDeltaText = FormatSignedDelta(yieldDelta, "+0.0;-0.0;0.0", " " + Loc.T("QaUnitPoint", "pt")),
            CpkText = cpk.HasValue
                ? cpk.Value.ToString("0.00", CultureInfo.InvariantCulture)
                : "—",
            CpkDeltaText = FormatSignedDelta(cpkDelta, "+0.00;-0.00;0.00", string.Empty),
            TaktText = averageTaktSeconds.HasValue
                ? FormatSeconds(averageTaktSeconds.Value)
                : "—",
            TaktDeltaText = FormatSignedDelta(taktDelta, "+0.0;-0.0;0.0", " " + Loc.T("QaUnitSecond", "s")),
            HasPeriodData = hasPeriodData,
            IsBenchmark = isBenchmark,
            YieldImproved = yieldDelta > 0.05,
            YieldDeclined = yieldDelta < -0.05,
            CpkImproved = cpkDelta > 0.005,
            CpkDeclined = cpkDelta < -0.005,
            TaktImproved = taktDelta < -0.05,
            TaktDeclined = taktDelta > 0.05
        };
    }

    private static string FormatComparisonRange(
        QualityPeriodMetrics period,
        DateTime fallbackFrom,
        DateTime fallbackTo)
    {
        var from = period.From == DateTime.MinValue ? fallbackFrom : period.From;
        var to = period.To == DateTime.MinValue ? fallbackTo : period.To;
        return $"{from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}";
    }

    private static string PercentText(double value)
        => value.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string FormatSignedDelta(
        double? value,
        string format,
        string suffix)
        => value.HasValue
            ? value.Value.ToString(format, CultureInfo.InvariantCulture) + suffix
            : "—";

    // ── 主动质量预警 ───────────────────────────────────────────────────────
}
