using System.Text.Json;

namespace OnlineTestSystem.Core.Services;

/// <summary>老程序 APRecdetail 一行的曲线计算所需字段（孔径/风量/吸入功率/效率）。</summary>
public sealed record LegacyCurvePoint(
    double HoleSize,
    double TestQ,
    double TestP2,
    double TestEta);

/// <summary>多孔曲线最大值结果（老程序 APRecHead.MaxP2Cal / MaxFlowCal）。</summary>
public sealed record LegacyCurveMaxResult(
    double MaxP2Cal,
    double MaxFlowCal,
    bool UsedMaxRecord);

/// <summary>
/// 老程序多孔全曲线最大值计算（AirParaCompute.ComputeMaxValues / GetMaxAirFlowByCurve /
/// CalculateCurveMax / CalculateZeroCrossX / ComputeRecordMaxValues 的 1:1 计算口径）。
/// <para>
/// 输入点按孔径降序排列（对应老 SQL <c>order by holesize desc</c>）。
/// 曲线拟合的索引/夹取规则按老代码逐行保留（含 count-1 取点与 1.1 倍回退）。
/// </para>
/// </summary>
public static class LegacyCurveCalculator
{
    private static readonly JsonSerializerOptions JsonOptions = new();

    public static LegacyCurveMaxResult Compute(IReadOnlyList<LegacyCurvePoint> points, bool useMaxRecord = false)
    {
        ArgumentNullException.ThrowIfNull(points);
        var ordered = points
            .OrderByDescending(x => x.HoleSize)
            .ToList();
        if (ordered.Count == 0)
            return new LegacyCurveMaxResult(0, 0, useMaxRecord);

        if (useMaxRecord)
        {
            // 老程序 max(TestQ)/max(TestP2) 直接写入，按 0.0 格式（1 位小数）落库。
            double maxQ = ordered.Max(x => x.TestQ);
            double maxP2 = ordered.Max(x => x.TestP2);
            return new LegacyCurveMaxResult(
                Math.Round(maxP2, 1),
                Math.Round(maxQ, 1),
                UsedMaxRecord: true);
        }

        double maxP2Cal = ordered.Count < 3
            ? ordered.Max(x => x.TestP2)
            : ComputeMaxP2Cal(ordered);
        double maxFlowCal = ordered.Count < 3
            ? ordered.Max(x => x.TestQ)
            : ComputeMaxFlowCal(ordered);

        // 老程序 SQL：MaxP2Cal 以 double(6,2) 落库（2 位），MaxFlowCal 以 "0.0" 字符串（1 位）。
        return new LegacyCurveMaxResult(
            Math.Round(maxP2Cal, 2),
            Math.Round(maxFlowCal, 1),
            UsedMaxRecord: false);
    }

    /// <summary>老程序 ComputeMaxValues：最小二乘二次曲线拟合求最大吸入功率。</summary>
    public static double ComputeMaxP2Cal(IReadOnlyList<LegacyCurvePoint> orderedDesc)
    {
        ArgumentNullException.ThrowIfNull(orderedDesc);
        int count = orderedDesc.Count;
        if (count == 0) return 0;
        if (count < 3) return orderedDesc.Max(x => x.TestP2);

        var array = new double[count + 1];   // TestQ
        var array2 = new double[count + 1];  // TestP2
        for (int i = 0; i < count; i++)
        {
            array[i + 1] = orderedDesc[i].TestQ;
            array2[i + 1] = orderedDesc[i].TestP2;
        }

        double num2 = 0;
        int num3 = 0;
        for (int j = 1; j < count; j++)
        {
            if (num2 < array2[j])
            {
                num2 = array2[j];
                num3 = j;
            }
        }

        double num4 = num2;
        if (num3 < 3) num3 = 1;
        else num3 -= 2;

        var array4 = new double[count + 1];
        var array3 = new double[count + 1];
        for (int k = num3; k < count; k++)
        {
            array4[k - num3 + 1] = array[k];
            array3[k - num3 + 1] = array2[k];
        }

        double num = 0;
        num2 = CalculateCurveMax(array4, array3, count - 1, ref num);
        if (num2 <= num4 || double.IsNaN(num2) || double.IsInfinity(num2))
            num2 = num4;
        if (num2 > num4 * 1.1)
            num2 = num4;
        return num2;
    }

    /// <summary>老程序 GetMaxAirFlowByCurve：Q-Eta 二次曲线过零点求最大风量。</summary>
    public static double ComputeMaxFlowCal(IReadOnlyList<LegacyCurvePoint> orderedDesc)
    {
        ArgumentNullException.ThrowIfNull(orderedDesc);
        int nHoleCount = orderedDesc.Count;
        if (nHoleCount == 0) return 0;
        if (nHoleCount < 3) return orderedDesc.Max(x => x.TestQ);

        var dX_2 = new double[nHoleCount + 1];
        var dY_2 = new double[nHoleCount + 1];
        for (int i = 0; i < nHoleCount; i++)
        {
            dX_2[i + 1] = orderedDesc[i].TestQ;
            dY_2[i + 1] = orderedDesc[i].TestEta;
        }

        double dMax_2 = 0;
        int nPos_2 = 0;
        for (int i = 1; i <= nHoleCount; i++)
        {
            if (dMax_2 < dX_2[i])
            {
                dMax_2 = dX_2[i];
                nPos_2 = i;
            }
        }

        double dMasEta = dMax_2;
        if (nPos_2 > nHoleCount - 4)
            return dMasEta;

        var dQ_2 = new double[nHoleCount + 1];
        var dEta_2 = new double[nHoleCount + 1];
        for (int i = nPos_2; i <= nHoleCount; i++)
        {
            dQ_2[i - nPos_2 + 1] = dX_2[i];
            dEta_2[i - nPos_2 + 1] = dY_2[i];
        }

        double dXzero = CalculateZeroCrossX(dQ_2, dEta_2, nHoleCount - 1);
        if (dXzero <= dMax_2 || double.IsNaN(dXzero) || double.IsInfinity(dXzero))
            dXzero = dMax_2;
        if (dXzero > dMax_2 * 1.1)
            dXzero = dMax_2;
        return dXzero;
    }

    /// <summary>
    /// 老程序 CalculateCurveMax：dX/dY 为 1 起始数组（下标 1..n），返回二次曲线顶点 dYmax，并输出顶点 X。
    /// </summary>
    public static double CalculateCurveMax(double[] dX, double[] dY, int n, ref double dXm)
    {
        double sXi = 0, sYi = 0, sXi2 = 0, sXiYi = 0, sXi3 = 0, sXi2Yi = 0, sXi4 = 0;
        for (int nIndex = 1; nIndex <= n; nIndex++)
        {
            double x = dX[nIndex];
            double y = dY[nIndex];
            sXi += x;
            sYi += y;
            sXi2 += x * x;
            sXiYi += x * y;
            sXi3 += x * x * x;
            sXi2Yi += x * x * y;
            sXi4 += x * x * x * x;
        }

        double K0 = n, K1 = sXi, K2 = sXi2, K3 = sXi3, K4 = sXi4;
        double dL = sYi, dM = sXiYi, dN = sXi2Yi;

        double A3 = ((dN * K1 - dM * K2) * (K2 * K0 - K1 * K1)
                     - (dM * K0 - dL * K1) * (K3 * K1 - K2 * K2))
                    / ((K4 * K1 - K3 * K2) * (K2 * K0 - K1 * K1)
                       - (K3 * K0 - K2 * K1) * (K3 * K1 - K2 * K2));
        double A2 = ((dM * K0 - dL * K1) - A3 * (K3 * K0 - K2 * K1))
                    / (K2 * K0 - K1 * K1);
        double A1 = (dL - K1 * A2 - K2 * A3) / K0;

        double Xm = -1 * A2 / (2 * A3);
        double Ym = A1 + A2 * Xm + A3 * Xm * Xm;
        dXm = Xm;
        return Ym;
    }

    /// <summary>老程序 CalculateZeroCrossX：dX/dY 为 1 起始数组（下标 1..n），返回较大实根。</summary>
    public static double CalculateZeroCrossX(double[] dX, double[] dY, int n)
    {
        double sXi = 0, sYi = 0, sXi2 = 0, sXiYi = 0, sXi3 = 0, sXi2Yi = 0, sXi4 = 0;
        for (int nIndex = 1; nIndex <= n; nIndex++)
        {
            double x = dX[nIndex];
            double y = dY[nIndex];
            sXi += x;
            sYi += y;
            sXi2 += x * x;
            sXiYi += x * y;
            sXi3 += x * x * x;
            sXi2Yi += x * x * y;
            sXi4 += x * x * x * x;
        }

        double K0 = n, K1 = sXi, K2 = sXi2, K3 = sXi3, K4 = sXi4;
        double dL = sYi, dM = sXiYi, dN = sXi2Yi;

        double A3 = ((dN * K1 - dM * K2) * (K2 * K0 - K1 * K1)
                     - (dM * K0 - dL * K1) * (K3 * K1 - K2 * K2))
                    / ((K4 * K1 - K3 * K2) * (K2 * K0 - K1 * K1)
                       - (K3 * K0 - K2 * K1) * (K3 * K1 - K2 * K2));
        double A2 = ((dM * K0 - dL * K1) - A3 * (K3 * K0 - K2 * K1))
                    / (K2 * K0 - K1 * K1);
        double A1 = (dL - K1 * A2 - K2 * A3) / K0;

        double Xz1 = (-A2 + Math.Sqrt(A2 * A2 - 4 * A3 * A1)) / (2 * A3);
        double Xz2 = (-A2 - Math.Sqrt(A2 * A2 - 4 * A3 * A1)) / (2 * A3);
        return Xz1 > Xz2 ? Xz1 : Xz2;
    }

    public static string SerializePoints(IEnumerable<LegacyCurvePoint> points)
        => JsonSerializer.Serialize(points.ToList(), JsonOptions);

    public static IReadOnlyList<LegacyCurvePoint> DeserializePoints(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<LegacyCurvePoint>();
        try
        {
            IReadOnlyList<LegacyCurvePoint>? parsed =
                JsonSerializer.Deserialize<List<LegacyCurvePoint>>(json, JsonOptions);
            return parsed ?? Array.Empty<LegacyCurvePoint>();
        }
        catch (JsonException)
        {
            return Array.Empty<LegacyCurvePoint>();
        }
    }
}
