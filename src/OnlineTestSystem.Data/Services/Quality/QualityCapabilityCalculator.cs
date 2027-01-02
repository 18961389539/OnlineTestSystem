using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>一次过程能力计算的完整结果。</summary>
public sealed record QualityCapabilityResult(
    int Count,
    double Mean,
    double SigmaWithin,
    double SigmaOverall,
    double? Lsl,
    double? Usl,
    double? Cp,
    double? Cpk,
    double? Pp,
    double? Ppk,
    double? CpLower,
    double? CpUpper,
    double? CpkLower,
    double? CpkUpper,
    double? PpLower,
    double? PpUpper,
    double? PpkLower,
    double? PpkUpper,
    double? NonNormalPp,
    double? NonNormalPpk,
    CapabilityMethod Method,
    SpcNormalitySummary Normality)
{
    public bool HasAnyLimit => Lsl.HasValue || Usl.HasValue;

    public bool IsNonNormalPercentile => Method == CapabilityMethod.NonNormalPercentile;

    public bool HasNonNormalPercentile => NonNormalPp.HasValue || NonNormalPpk.HasValue;
}

/// <summary>
/// 质量统计与 SPC 共用的过程能力计算口径，避免两处各写一份导致同一项两个 Cpk。
///
/// · 正态口径：Cp/Cpk 用组内 σ（移动极差法默认，可选连续子组法），Pp/Ppk 用整体 σ；
/// · 单边规格（只有 LSL 或 USL）：仍计算对应的 Cpk/Ppk，Cp/Pp 需要双边带宽故留空；
/// · 非正态（Anderson-Darling p &lt; 0.01 且样本足够）：正态口径的 Cp/Cpk/Pp/Ppk 仍照常给出，
///   另按 ISO 22514-2 百分位法补充 NonNormalPp/NonNormalPpk
///   （Pp = (USL-LSL)/(P99.865-P0.135)，Ppk 按中位数到两侧分位距离取小），
///   由界面标注「非正态，建议参考百分位指数」，避免直接用正态指数误判偏态分布；
/// · 正态口径下给出 Cp/Cpk/Pp/Ppk 的 95% 近似置信区间（n ≥ 2）。
/// </summary>
public static class QualityCapabilityCalculator
{
    private const double Z95 = 1.959963984540054;
    private const double PercentileLow = 0.00135;
    private const double PercentileHigh = 0.99865;
    private const double PercentileMedian = 0.5;

    /// <summary>子组法的 d2 常数表（n = 2..10）。</summary>
    private static readonly double[] SubgroupD2 =
    {
        0, 0, 1.128, 1.693, 2.059, 2.326, 2.534, 2.704, 2.847, 2.970, 3.078
    };

    public static QualityCapabilityResult Compute(
        IReadOnlyList<double> values,
        double? lsl,
        double? usl,
        CapabilitySigmaMethod sigmaMethod = CapabilitySigmaMethod.MovingRange,
        int subgroupSize = SpcThresholds.DefaultSubgroupSize,
        SpcNormalitySummary? normality = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        // 单侧或两侧限值都必须是有限数；两侧都有时必须上限大于下限才具备带宽意义。
        double? lo = lsl.HasValue && double.IsFinite(lsl.Value) ? lsl.Value : null;
        double? hi = usl.HasValue && double.IsFinite(usl.Value) ? usl.Value : null;
        if (lo.HasValue && hi.HasValue && hi.Value <= lo.Value)
        {
            lo = null;
            hi = null;
        }

        int n = values.Count;
        double mean = n > 0 ? values.Average() : 0;
        double sumSq = 0;
        for (int i = 0; i < n; i++)
        {
            double d = values[i] - mean;
            sumSq += d * d;
        }
        double sigmaOverall = n > 1 ? Math.Sqrt(sumSq / (n - 1)) : 0;
        double sigmaWithin = ComputeSigmaWithin(values, sigmaMethod, subgroupSize);

        normality ??= AnalyzeNormality(values);
        bool usePercentile = normality.Verdict == SpcNormalityVerdict.NonNormal
                             && n >= SpcThresholds.MinNormalitySamples;

        double? cp = null, cpk = null, pp = null, ppk = null;
        double? cpLower = null, cpUpper = null, cpkLower = null, cpkUpper = null;
        double? ppLower = null, ppUpper = null, ppkLower = null, ppkUpper = null;
        double? nonNormalPp = null, nonNormalPpk = null;

        bool hasAny = lo.HasValue || hi.HasValue;
        if (hasAny)
        {
            if (lo.HasValue && hi.HasValue)
            {
                double width = hi.Value - lo.Value;
                if (sigmaWithin > 1e-12) cp = width / (6 * sigmaWithin);
                if (sigmaOverall > 1e-12) pp = width / (6 * sigmaOverall);
            }

            if (sigmaWithin > 1e-12)
                cpk = NormalCpk(mean, sigmaWithin, lo, hi);
            if (sigmaOverall > 1e-12)
                ppk = NormalCpk(mean, sigmaOverall, lo, hi);

            (cpLower, cpUpper) = ConfidenceInterval(cp, n, indexIsCapacityRatio: true);
            (ppLower, ppUpper) = ConfidenceInterval(pp, n, indexIsCapacityRatio: true);
            (cpkLower, cpkUpper) = ConfidenceInterval(cpk, n, indexIsCapacityRatio: false);
            (ppkLower, ppkUpper) = ConfidenceInterval(ppk, n, indexIsCapacityRatio: false);

            cp = Round3(cp);
            pp = Round3(pp);
            cpk = Round3(cpk);
            ppk = Round3(ppk);
            cpLower = Round3(cpLower);
            cpUpper = Round3(cpUpper);
            ppLower = Round3(ppLower);
            ppUpper = Round3(ppUpper);
            cpkLower = Round3(cpkLower);
            cpkUpper = Round3(cpkUpper);
            ppkLower = Round3(ppkLower);
            ppkUpper = Round3(ppkUpper);

            if (usePercentile)
            {
                var sorted = values.OrderBy(x => x).ToList();
                double median = PercentileInterpolated(sorted, PercentileMedian);
                double pLow = PercentileInterpolated(sorted, PercentileLow);
                double pHigh = PercentileInterpolated(sorted, PercentileHigh);
                if (lo.HasValue && hi.HasValue)
                {
                    double spread = pHigh - pLow;
                    if (spread > 1e-12) nonNormalPp = Round3((hi.Value - lo.Value) / spread);
                    nonNormalPpk = Round3(MinNullable(
                        RatioOrNull(hi.Value - median, pHigh - median),
                        RatioOrNull(median - lo.Value, median - pLow)));
                }
                else if (hi.HasValue)
                {
                    nonNormalPpk = Round3(RatioOrNull(hi.Value - median, pHigh - median));
                }
                else if (lo.HasValue)
                {
                    nonNormalPpk = Round3(RatioOrNull(median - lo.Value, median - pLow));
                }
            }
        }

        return new QualityCapabilityResult(
            Count: n,
            Mean: mean,
            SigmaWithin: sigmaWithin,
            SigmaOverall: sigmaOverall,
            Lsl: lo,
            Usl: hi,
            Cp: cp,
            Cpk: cpk,
            Pp: pp,
            Ppk: ppk,
            CpLower: cpLower,
            CpUpper: cpUpper,
            CpkLower: cpkLower,
            CpkUpper: cpkUpper,
            PpLower: ppLower,
            PpUpper: ppUpper,
            PpkLower: ppkLower,
            PpkUpper: ppkUpper,
            NonNormalPp: nonNormalPp,
            NonNormalPpk: nonNormalPpk,
            Method: usePercentile ? CapabilityMethod.NonNormalPercentile : CapabilityMethod.Normal,
            Normality: normality);
    }

    /// <summary>组内 σ：默认移动极差法（MRbar / d2(2)），可选连续子组极差法（Rbar / d2(n)）。</summary>
    public static double ComputeSigmaWithin(
        IReadOnlyList<double> values,
        CapabilitySigmaMethod method = CapabilitySigmaMethod.MovingRange,
        int subgroupSize = SpcThresholds.DefaultSubgroupSize)
    {
        int n = values.Count;
        if (n < 2) return 0;

        if (method == CapabilitySigmaMethod.Subgroup)
        {
            int size = Math.Clamp(subgroupSize, 2, SubgroupD2.Length - 1);
            int groups = n / size;
            if (groups >= 2)
            {
                double rangeSum = 0;
                for (int g = 0; g < groups; g++)
                {
                    double min = double.MaxValue, max = double.MinValue;
                    for (int i = 0; i < size; i++)
                    {
                        double v = values[g * size + i];
                        if (v < min) min = v;
                        if (v > max) max = v;
                    }
                    rangeSum += max - min;
                }
                double rBar = rangeSum / groups;
                return rBar / SubgroupD2[size];
            }
            // 子组数不足 2 组时退化为移动极差法，至少不给出不可靠的 0。
        }

        double mrSum = 0;
        for (int i = 1; i < n; i++) mrSum += Math.Abs(values[i] - values[i - 1]);
        double mrBar = mrSum / (n - 1);
        return mrBar > 0 ? mrBar / SpcThresholds.MovingRangeD2 : 0;
    }

    /// <summary>Anderson-Darling 正态性检验（均值与标准差由样本估计）。</summary>
    public static SpcNormalitySummary AnalyzeNormality(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        int n = values.Count;
        var sorted = values.OrderBy(x => x).ToList();
        double mean = n > 0 ? sorted.Average() : 0;
        double s = n > 1 ? Math.Sqrt(sorted.Sum(v => (v - mean) * (v - mean)) / (n - 1)) : 0;

        double skewness = 0, kurtosis = 0;
        if (n >= 3 && s > 1e-12)
        {
            double m3 = 0, m4 = 0;
            foreach (double v in sorted)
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
            double zLow = (sorted[i] - mean) / s;
            double zHigh = (sorted[n - 1 - i] - mean) / s;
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

    /// <summary>线性插值分位数（与旧 SpcService 的 NormalCdf/Percentile 口径一致）。</summary>
    public static double PercentileInterpolated(IReadOnlyList<double> sortedAscending, double percentile)
    {
        if (sortedAscending.Count == 0) return 0;
        if (sortedAscending.Count == 1) return sortedAscending[0];
        double position = (sortedAscending.Count - 1) * percentile;
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper) return sortedAscending[lower];
        return sortedAscending[lower] + (sortedAscending[upper] - sortedAscending[lower]) * (position - lower);
    }

    private static double? NormalCpk(double mean, double sigma, double? lsl, double? usl)
    {
        double? upper = usl.HasValue ? (usl.Value - mean) / (3 * sigma) : null;
        double? lower = lsl.HasValue ? (mean - lsl.Value) / (3 * sigma) : null;
        if (upper.HasValue && lower.HasValue) return Math.Min(upper.Value, lower.Value);
        return upper ?? lower;
    }

    private static double? RatioOrNull(double numerator, double denominator)
        => denominator > 1e-12 ? numerator / denominator : null;

    private static double? MinNullable(double? a, double? b)
    {
        if (a.HasValue && b.HasValue) return Math.Min(a.Value, b.Value);
        return a ?? b;
    }

    /// <summary>
    /// 95% 近似置信区间：
    /// · Cp/Pp（仅双边带宽）：SE = index / sqrt(2(n-1))（σ 估计的标准差近似）；
    /// · Cpk/Ppk（单边/双边通用）：SE ≈ sqrt(1/(9n) + index²/(2(n-1)))。
    /// 样本 <2 时不提供。区间下界不做 0 截断，如实反映小样本的不确定性。
    /// </summary>
    private static (double? Lower, double? Upper) ConfidenceInterval(double? index, int n, bool indexIsCapacityRatio)
    {
        if (!index.HasValue || n < 2 || !double.IsFinite(index.Value)) return (null, null);
        double se = indexIsCapacityRatio
            ? Math.Abs(index.Value) / Math.Sqrt(2.0 * (n - 1))
            : Math.Sqrt(1.0 / (9.0 * n) + index.Value * index.Value / (2.0 * (n - 1)));
        return (index.Value - Z95 * se, index.Value + Z95 * se);
    }

    private static double? Round3(double? value)
        => value.HasValue && double.IsFinite(value.Value) ? Math.Round(value.Value, 3) : null;

    private static double? Round3(double value)
        => double.IsFinite(value) ? Math.Round(value, 3) : null;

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
    public static double NormalCdf(double z)
    {
        double t = 1.0 / (1.0 + 0.2316419 * Math.Abs(z));
        double density = 0.3989422804014327 * Math.Exp(-z * z / 2.0);
        double tail = density * t * (0.319381530
                                      + t * (-0.356563782
                                              + t * (1.781477937
                                                     + t * (-1.821255978 + t * 1.330274429))));
        return z >= 0 ? 1 - tail : tail;
    }
}
