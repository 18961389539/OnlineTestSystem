using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Data.Services;

/// <summary>单条记录在某个孔径上的曲线点值（按孔径归并）。</summary>
public readonly record struct CurveHoleValues(
    double HoleSizeMm,
    double Flow,
    double InletPower,
    double Efficiency);

/// <summary>相邻孔径风量倒挂明细。</summary>
public readonly record struct CurveFlowOrderViolation(
    double HigherHoleMm,
    double LowerHoleMm,
    double HigherHoleFlow,
    double LowerHoleFlow)
{
    public double ViolationPercent => HigherHoleFlow > 1e-12
        ? (LowerHoleFlow - HigherHoleFlow) / HigherHoleFlow * 100.0
        : 100.0;
}

/// <summary>
/// 空气性能曲线（真空度–风量–吸入功率曲线）的纯计算工具：
/// 解析曲线点、按孔径取值、饱满度（P2–Q 曲线下的归一化面积）、P2–Q 二次拟合 R²、
/// 峰值点、风量顺序检查与期望孔位计算。供质量曲线统计服务与单元测试共用。
/// </summary>
public static class QualityCurveAnalyzer
{
    public static IReadOnlyList<LegacyCurvePoint> ParsePoints(string? curvePointsJson)
    {
        var raw = LegacyCurveCalculator.DeserializePoints(curvePointsJson);
        if (raw.Count == 0) return Array.Empty<LegacyCurvePoint>();

        var result = new List<LegacyCurvePoint>(raw.Count);
        foreach (var point in raw)
        {
            if (point == null) continue;
            if (!double.IsFinite(point.HoleSize) || point.HoleSize < 0) continue;
            if (!double.IsFinite(point.TestQ) || !double.IsFinite(point.TestP2) || !double.IsFinite(point.TestEta)) continue;
            result.Add(point);
        }
        return result;
    }

    public static double RoundHole(double holeSizeMm) => Math.Round(holeSizeMm, 3);

    /// <summary>按孔径（3 位小数）归并同一记录内的曲线点；同孔径重复时取最后一个。</summary>
    public static IReadOnlyDictionary<double, CurveHoleValues> ByHole(IReadOnlyList<LegacyCurvePoint> points)
    {
        var map = new Dictionary<double, CurveHoleValues>();
        foreach (var point in points)
        {
            double hole = RoundHole(point.HoleSize);
            map[hole] = new CurveHoleValues(hole, point.TestQ, point.TestP2, point.TestEta);
        }
        return map;
    }

    /// <summary>
    /// 曲线饱满度：把曲线点按风量 Q 升序排列，梯形积分得到 P2–Q 曲线下面积，
    /// 再除以 Qmax × P2max 的矩形面积并折算百分比。理想三角形约 50%，鼓形曲线更高、塌陷曲线更低。
    /// 点数不足或 Qmax / P2max 非正时返回 null。
    /// </summary>
    public static double? ComputeFullnessPercent(IReadOnlyList<LegacyCurvePoint> points)
    {
        if (points.Count < 2) return null;
        var ordered = points.OrderBy(p => p.TestQ).ToList();
        double qMax = ordered[^1].TestQ;
        double p2Max = ordered.Max(p => p.TestP2);
        if (qMax <= 1e-9 || p2Max <= 1e-9) return null;

        double area = 0;
        for (int i = 1; i < ordered.Count; i++)
        {
            double dq = ordered[i].TestQ - ordered[i - 1].TestQ;
            if (dq <= 0) continue;
            area += 0.5 * (ordered[i].TestP2 + ordered[i - 1].TestP2) * dq;
        }
        if (area <= 0) return null;
        return Math.Round(area / (qMax * p2Max) * 100.0, 2);
    }

    /// <summary>
    /// P2–Q 二次多项式最小二乘拟合的决定系数 R²。
    /// 至少 4 个点且至少 3 个不同风量、P2 有波动时才计算；退化输入返回 null。
    /// </summary>
    public static double? ComputeQuadraticR2(IReadOnlyList<LegacyCurvePoint> points)
    {
        if (points.Count < QualityCurveKeys.MinPointsForShape) return null;
        if (points.Select(p => Math.Round(p.TestQ, 6)).Distinct().Count() < 3) return null;

        double s0 = points.Count, s1 = 0, s2 = 0, s3 = 0, s4 = 0;
        double t0 = 0, t1 = 0, t2 = 0;
        foreach (var p in points)
        {
            double x = p.TestQ, y = p.TestP2;
            double x2 = x * x;
            s1 += x;
            s2 += x2;
            s3 += x2 * x;
            s4 += x2 * x2;
            t0 += y;
            t1 += x * y;
            t2 += x2 * y;
        }

        // Cramer 法则解正规方程 [s0 s1 s2; s1 s2 s3; s2 s3 s4] * [a b c]^T = [t0 t1 t2]^T
        double det = s0 * (s2 * s4 - s3 * s3)
                     - s1 * (s1 * s4 - s3 * s2)
                     + s2 * (s1 * s3 - s2 * s2);
        if (Math.Abs(det) < 1e-12) return null;

        double detA = t0 * (s2 * s4 - s3 * s3)
                      - s1 * (t1 * s4 - s3 * t2)
                      + s2 * (t1 * s3 - s2 * t2);
        double detB = s0 * (t1 * s4 - s3 * t2)
                      - t0 * (s1 * s4 - s3 * s2)
                      + s2 * (s1 * t2 - t1 * s2);
        double detC = s0 * (s2 * t2 - s3 * t1)
                      - s1 * (s1 * t2 - t1 * s2)
                      + t0 * (s1 * s3 - s2 * s2);
        double a = detA / det, b = detB / det, c = detC / det;

        double meanY = t0 / s0;
        double sst = 0, sse = 0;
        foreach (var p in points)
        {
            double predicted = a + b * p.TestQ + c * p.TestQ * p.TestQ;
            double dy = p.TestP2 - predicted;
            sse += dy * dy;
            double dm = p.TestP2 - meanY;
            sst += dm * dm;
        }
        if (sst <= 1e-12) return null;
        double r2 = 1.0 - sse / sst;
        return Math.Round(Math.Clamp(r2, 0.0, 1.0), 4);
    }

    /// <summary>曲线点中吸入功率最大的点（峰值风量 / 峰值吸入功率）。</summary>
    public static LegacyCurvePoint? FindPeakPoint(IReadOnlyList<LegacyCurvePoint> points)
    {
        LegacyCurvePoint? best = null;
        foreach (var point in points)
        {
            if (best == null || point.TestP2 > best.TestP2) best = point;
        }
        return best;
    }

    /// <summary>
    /// 风量顺序检查：孔径从大到小时风量不应明显上升（大孔通气面积更大、风量更高）。
    /// 小孔风量超过相邻大孔风量 × (1 + 容差%) 时返回最严重的一处。
    /// </summary>
    public static CurveFlowOrderViolation? FindFlowOrderViolation(
        IReadOnlyList<LegacyCurvePoint> points,
        double tolerancePercent = QualityCurveKeys.FlowOrderTolerancePercent)
    {
        if (points.Count < 2) return null;
        var ordered = points
            .GroupBy(p => RoundHole(p.HoleSize))
            .Select(g => g.Last())
            .OrderByDescending(p => p.HoleSize)
            .ToList();

        double tolerance = Math.Max(0, tolerancePercent) / 100.0;
        CurveFlowOrderViolation? worst = null;
        double worstPercent = 0;
        for (int i = 1; i < ordered.Count; i++)
        {
            var higher = ordered[i - 1];
            var lower = ordered[i];
            if (higher.HoleSize - lower.HoleSize <= 1e-9) continue;

            bool violation = higher.TestQ > 1e-12
                ? lower.TestQ > higher.TestQ * (1 + tolerance)
                : lower.TestQ > 1e-12;
            if (!violation) continue;

            var candidate = new CurveFlowOrderViolation(
                higher.HoleSize, lower.HoleSize, higher.TestQ, lower.TestQ);
            if (candidate.ViolationPercent > worstPercent)
            {
                worstPercent = candidate.ViolationPercent;
                worst = candidate;
            }
        }
        return worst;
    }

    /// <summary>按冻结快照列出该配方版本应有曲线的孔位（启用步骤的孔板直径）；旧快照无孔径信息时返回空。</summary>
    public static IReadOnlyList<double> ExpectedHoles(SpecSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.HasStepLimits) return Array.Empty<double>();
        var holes = new List<double>();
        foreach (string step in snapshot.Steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var limit = snapshot.StepLimit(step);
            if (limit == null || !double.IsFinite(limit.HoleSizeMm)) continue;
            holes.Add(RoundHole(limit.HoleSizeMm));
        }
        holes = holes.Distinct().OrderByDescending(x => x).ToList();
        // 历史快照的 HoleSizeMm 全为默认 0：无法区分各步骤孔位，不做缺失孔位判断。
        if (holes.Count == 0 || holes.All(h => h <= 0)) return Array.Empty<double>();
        return holes;
    }

    /// <summary>按孔径匹配记录快照中的唯一测试步骤；匹配不到或多个步骤同孔径时返回 null。</summary>
    public static string? StepForHole(SpecSnapshot? snapshot, double holeSizeMm)
    {
        if (snapshot == null || !snapshot.HasStepLimits) return null;
        double hole = RoundHole(holeSizeMm);
        var matches = snapshot.StepLimits
            .Where(limit => limit != null && Math.Abs(RoundHole(limit.HoleSizeMm) - hole) <= 0.001)
            .Select(limit => limit.Step)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>取记录在某孔位/步骤上冻结的真空度列；无法唯一确定步骤或快照未冻结孔位时返回 null。</summary>
    public static double? VacuumForHole(TestRecord record, SpecSnapshot? snapshot, double holeSizeMm)
    {
        string? step = StepForHole(snapshot, holeSizeMm);
        if (step == null) return null;
        double value = step.ToUpperInvariant() switch
        {
            "OPEN" => record.TestOpenVac,
            "ETA1" => record.TestVacuum1,
            "ETA2" => record.TestVacuum2,
            "ETA3" => record.TestVacuum3,
            "VAC" => record.TestVacuum,
            _ => double.NaN
        };
        return double.IsFinite(value) ? value : null;
    }

    /// <summary>将曲线点指标键映射到判定的指标键；未知指标返回 null。</summary>
    public static string? MetricJudgeKey(string metricKey) => metricKey switch
    {
        QualityCurveKeys.MetricFlow => JudgeItemKeys.Flow,
        QualityCurveKeys.MetricInletPower => JudgeItemKeys.InletPower,
        QualityCurveKeys.MetricEfficiency => JudgeItemKeys.InletEfficiency,
        QualityCurveKeys.MetricVacuum => JudgeItemKeys.Vacuum,
        _ => null
    };

    /// <summary>将曲线点指标键映射到统计/单位体系里的测量项键。</summary>
    public static string MetricUnitKey(string metricKey) => metricKey switch
    {
        QualityCurveKeys.MetricFlow => QualityStatisticsKeys.ItemFlow,
        QualityCurveKeys.MetricInletPower => QualityStatisticsKeys.ItemP2,
        QualityCurveKeys.MetricEfficiency => QualityStatisticsKeys.ItemEfficiency,
        QualityCurveKeys.MetricVacuum => QualityStatisticsKeys.ItemVacuum,
        _ => string.Empty
    };
}
