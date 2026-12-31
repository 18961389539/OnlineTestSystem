using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 独立的数据质量处理层：提供中位数滤波、截尾平均、MAD 异常检测、滑动标准差、
/// 线性回归斜率、连续相同值（传感器冻结）检测与时间戳检查，并保留原始样本、
/// 记录每个被剔除样本的原因。正式测试采用何种处理方法由
/// <see cref="DataQualityOptions.FormalMethod"/> 决定并随测试记录冻结。
/// </summary>
public static class DataQualityProcessor
{
    private const int StackThreshold = 256;

    /// <summary>中位数。</summary>
    public static double Median(IReadOnlyList<double> values)
    {
        if (values == null || values.Count == 0) return double.NaN;
        if (values is double[] array) return MedianOfSpan(array);
        int n = values.Count;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values[i];
        double result = MedianSorted(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double MedianOfSpan(ReadOnlySpan<double> values)
    {
        int n = values.Length;
        if (n == 0) return double.NaN;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        values.CopyTo(buffer);
        double result = MedianSorted(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double MedianSorted(Span<double> sorted)
    {
        int n = sorted.Length;
        if (n == 0) return double.NaN;
        sorted.Sort();
        int mid = n / 2;
        return n % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    /// <summary>
    /// 中位数滤波：窗口内取中位数，用于抑制单点尖峰。
    /// 边界处使用最近的完整窗口，避免末端尖峰因窗口缩小而被漏掉。
    /// </summary>
    public static double[] MedianFilter(IReadOnlyList<double> values, int windowSize)
    {
        int count = values?.Count ?? 0;
        var result = new double[count];
        if (count == 0) return result;
        if (values is double[] array)
        {
            MedianFilterInto(array, windowSize, result);
            return result;
        }
        double[] source = new double[count];
        for (int i = 0; i < count; i++) source[i] = values![i];
        MedianFilterInto(source, windowSize, result);
        return result;
    }

    private static void MedianFilterInto(ReadOnlySpan<double> source, int windowSize, Span<double> result)
    {
        int count = source.Length;
        if (count == 0) return;
        int w = Math.Clamp(windowSize, 1, count);
        if (w % 2 == 0 && w > 1) w--;
        int half = w / 2;
        double[]? rented = null;
        Span<double> buffer = w <= StackThreshold
            ? stackalloc double[w]
            : (rented = ArrayPool<double>.Shared.Rent(w)).AsSpan(0, w);
        for (int i = 0; i < count; i++)
        {
            int start = Math.Clamp(i - half, 0, count - w);
            for (int j = 0; j < w; j++) buffer[j] = source[start + j];
            buffer.Sort();
            result[i] = w % 2 == 1 ? buffer[w / 2] : (buffer[w / 2 - 1] + buffer[w / 2]) / 2.0;
        }
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
    }

    /// <summary>截尾平均：排序后两端各去掉 <paramref name="trimFraction"/> 比例后取平均。</summary>
    public static double TrimmedMean(IReadOnlyList<double> values, double trimFraction)
    {
        if (values == null || values.Count == 0) return double.NaN;
        if (values is double[] array) return TrimmedMeanOfSpan(array, trimFraction);
        int n = values.Count;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values[i];
        double result = TrimmedMeanSorted(buffer, trimFraction);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double TrimmedMeanOfSpan(ReadOnlySpan<double> values, double trimFraction)
    {
        int n = values.Length;
        if (n == 0) return double.NaN;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        values.CopyTo(buffer);
        double result = TrimmedMeanSorted(buffer, trimFraction);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double TrimmedMeanSorted(Span<double> sorted, double trimFraction)
    {
        int n = sorted.Length;
        if (n == 0) return double.NaN;
        sorted.Sort();
        int k = (int)Math.Floor(n * Math.Clamp(trimFraction, 0, 0.49));
        while (k > 0 && n - 2 * k < 1) k--;
        int count = n - 2 * k;
        double sum = 0;
        for (int i = k; i < k + count; i++) sum += sorted[i];
        return sum / count;
    }

    /// <summary>一次排序同时得到中位数与截尾平均，避免重复复制/排序同一序列。</summary>
    private static void MedianAndTrimmedMeanOfSpan(
        ReadOnlySpan<double> values, double trimFraction, out double median, out double trimmed)
    {
        int n = values.Length;
        if (n == 0)
        {
            median = double.NaN;
            trimmed = double.NaN;
            return;
        }
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        values.CopyTo(buffer);
        buffer.Sort();
        int mid = n / 2;
        median = n % 2 == 1 ? buffer[mid] : (buffer[mid - 1] + buffer[mid]) / 2.0;
        int k = (int)Math.Floor(n * Math.Clamp(trimFraction, 0, 0.49));
        while (k > 0 && n - 2 * k < 1) k--;
        int count = n - 2 * k;
        double sum = 0;
        for (int i = k; i < k + count; i++) sum += buffer[i];
        trimmed = sum / count;
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
    }

    /// <summary>MAD（绝对中位差）。</summary>
    public static double Mad(IReadOnlyList<double> values, double? median = null)
    {
        if (values == null || values.Count == 0) return double.NaN;
        if (values is double[] array) return MadOfSpan(array, median);
        int n = values.Count;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values[i];
        double result = MadOfSpan(buffer, median);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double MadOfSpan(ReadOnlySpan<double> values, double? median)
    {
        int n = values.Length;
        if (n == 0) return double.NaN;
        double med = median ?? MedianOfSpan(values);
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = Math.Abs(values[i] - med);
        double result = MedianSorted(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    /// <summary>MAD 修正 z 分数使用的稳健尺度，带相对中位数的下限防止恒定时除零。</summary>
    public static double MadScale(IReadOnlyList<double> values, double median, DataQualityOptions options)
    {
        var opt = options.Normalized();
        if (values == null || values.Count == 0) return Math.Max(1e-9, Math.Abs(median) * opt.MadRelativeFloor);
        if (values is double[] array) return MadScaleOfSpan(array, median, opt);
        int n = values.Count;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values[i];
        double result = MadScaleOfSpan(buffer, median, opt);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double MadScaleOfSpan(ReadOnlySpan<double> values, double median, DataQualityOptions opt)
    {
        double mad = MadOfSpan(values, median);
        double raw = double.IsFinite(mad) ? mad * opt.MadScaleFactor : 0;
        double floor = Math.Max(1e-9, Math.Abs(median) * opt.MadRelativeFloor);
        return Math.Max(raw, floor);
    }

    /// <summary>MAD 异常检测：返回每个点是否为离群点。</summary>
    public static bool[] DetectMadOutliers(IReadOnlyList<double> values, DataQualityOptions? options = null)
    {
        var opt = (options ?? DataQualityOptions.Default).Normalized();
        int n = values?.Count ?? 0;
        var flags = new bool[n];
        if (n == 0) return flags;

        double[]? rented = null;
        Span<double> finiteBuffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        int finiteCount = 0;
        for (int i = 0; i < n; i++)
        {
            double v = values![i];
            if (double.IsFinite(v)) finiteBuffer[finiteCount++] = v;
        }
        if (finiteCount == 0)
        {
            if (rented != null) ArrayPool<double>.Shared.Return(rented);
            return flags;
        }
        ReadOnlySpan<double> finite = finiteBuffer[..finiteCount];
        double median = MedianOfSpan(finite);
        double scale = MadScaleOfSpan(finite, median, opt);
        for (int i = 0; i < n; i++)
        {
            double v = values![i];
            if (!double.IsFinite(v)) continue;
            flags[i] = Math.Abs(v - median) / scale > opt.MadThreshold;
        }
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return flags;
    }

    /// <summary>滑动标准差（相对均值的百分比，取序列最后一个窗口）。</summary>
    public static double RollingStandardDeviationPct(IReadOnlyList<double> values, int windowSize)
    {
        if (values == null || values.Count < 2) return 0;
        int w = Math.Max(2, windowSize);
        int start = Math.Max(0, values.Count - w);
        int length = values.Count - start;
        if (values is double[] array)
            return StandardDeviationPctOfSpan(array.AsSpan(start, length));
        double[]? rented = null;
        Span<double> buffer = length <= StackThreshold
            ? stackalloc double[length]
            : (rented = ArrayPool<double>.Shared.Rent(length)).AsSpan(0, length);
        for (int i = 0; i < length; i++) buffer[i] = values[start + i];
        double result = StandardDeviationPctOfSpan(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    /// <summary>一段数据的标准差相对均值的百分比（总体标准差）。</summary>
    public static double StandardDeviationPct(IReadOnlyList<double> values)
    {
        if (values == null || values.Count < 2) return 0;
        if (values is double[] array) return StandardDeviationPctOfSpan(array);
        int n = values.Count;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values[i];
        double result = StandardDeviationPctOfSpan(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    internal static double StandardDeviationPct(ReadOnlySpan<double> values)
        => StandardDeviationPctOfSpan(values);

    private static double StandardDeviationPctOfSpan(ReadOnlySpan<double> values)
    {
        int n = values.Length;
        if (n < 2) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += values[i];
        double mean = sum / n;
        double varianceSum = 0;
        for (int i = 0; i < n; i++)
        {
            double d = values[i] - mean;
            varianceSum += d * d;
        }
        double variance = varianceSum / n;
        double std = Math.Sqrt(variance);
        if (Math.Abs(mean) < 1e-9) return std <= 1e-9 ? 0 : 100.0;
        return std / Math.Abs(mean) * 100.0;
    }

    /// <summary>最小二乘线性回归斜率（以样本序号为自变量，每个样本的变化量）。</summary>
    public static double LinearRegressionSlope(IReadOnlyList<double> values)
    {
        int n = values?.Count ?? 0;
        if (n < 2) return 0;
        if (values is double[] array) return LinearRegressionSlopeOfSpan(array);
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values![i];
        double result = LinearRegressionSlopeOfSpan(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    private static double LinearRegressionSlopeOfSpan(ReadOnlySpan<double> values)
    {
        int n = values.Length;
        if (n < 2) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += values[i];
        double yMean = sum / n;
        double xMean = (n - 1) / 2.0;
        double numerator = 0;
        double denominator = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = i - xMean;
            numerator += dx * (values[i] - yMean);
            denominator += dx * dx;
        }
        return denominator > 0 ? numerator / denominator : 0;
    }

    /// <summary>线性回归斜率相对均值的百分比（每个样本变化百分比）。</summary>
    public static double LinearRegressionSlopePct(IReadOnlyList<double> values)
    {
        if (values == null || values.Count < 2) return 0;
        if (values is double[] array) return LinearRegressionSlopePctOfSpan(array);
        int n = values.Count;
        double[]? rented = null;
        Span<double> buffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rented = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        for (int i = 0; i < n; i++) buffer[i] = values[i];
        double result = LinearRegressionSlopePctOfSpan(buffer);
        if (rented != null) ArrayPool<double>.Shared.Return(rented);
        return result;
    }

    internal static double LinearRegressionSlopePct(ReadOnlySpan<double> values)
        => LinearRegressionSlopePctOfSpan(values);

    private static double LinearRegressionSlopePctOfSpan(ReadOnlySpan<double> values)
    {
        int n = values.Length;
        if (n < 2) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += values[i];
        double mean = sum / n;
        double xMean = (n - 1) / 2.0;
        double numerator = 0;
        double denominator = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = i - xMean;
            numerator += dx * (values[i] - mean);
            denominator += dx * dx;
        }
        double slope = denominator > 0 ? numerator / denominator : 0;
        if (Math.Abs(mean) < 1e-9) return Math.Abs(slope) <= 1e-9 ? 0 : 100.0;
        return Math.Abs(slope) / Math.Abs(mean) * 100.0;
    }

    /// <summary>同一窗口同时计算滑动标准差百分比与线性回归斜率百分比，共享同一次均值与副本。</summary>
    internal static void ComputeWindowStdAndSlopePct(
        ReadOnlySpan<double> values, out double stdPct, out double slopePct)
    {
        int n = values.Length;
        if (n < 2)
        {
            stdPct = 0;
            slopePct = 0;
            return;
        }
        double sum = 0;
        for (int i = 0; i < n; i++) sum += values[i];
        double mean = sum / n;

        double varianceSum = 0;
        for (int i = 0; i < n; i++)
        {
            double d = values[i] - mean;
            varianceSum += d * d;
        }
        double std = Math.Sqrt(varianceSum / n);
        stdPct = Math.Abs(mean) < 1e-9 ? (std <= 1e-9 ? 0 : 100.0) : std / Math.Abs(mean) * 100.0;

        double xMean = (n - 1) / 2.0;
        double numerator = 0;
        double denominator = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = i - xMean;
            numerator += dx * (values[i] - mean);
            denominator += dx * dx;
        }
        double slope = denominator > 0 ? numerator / denominator : 0;
        slopePct = Math.Abs(mean) < 1e-9 ? (Math.Abs(slope) <= 1e-9 ? 0 : 100.0) : Math.Abs(slope) / Math.Abs(mean) * 100.0;
    }

    /// <summary>连续相同值检测：返回最长相同值连续段长度与起始下标（0 表示无）。</summary>
    public static (int MaxRun, int StartIndex) LongestIdenticalRun(IReadOnlyList<double> values, double epsilon)
    {
        int n = values?.Count ?? 0;
        if (n == 0) return (0, 0);
        int bestRun = 1, bestStart = 0;
        int run = 1, start = 0;
        for (int i = 1; i < n; i++)
        {
            if (double.IsFinite(values![i]) && double.IsFinite(values[i - 1])
                && Math.Abs(values[i] - values[i - 1]) <= epsilon)
            {
                run++;
            }
            else
            {
                run = 1;
                start = i;
            }
            if (run > bestRun)
            {
                bestRun = run;
                bestStart = start;
            }
        }
        return (bestRun, bestStart);
    }

    private static (int MaxRun, int StartIndex) LongestIdenticalRun(ReadOnlySpan<double> values, double epsilon)
    {
        int n = values.Length;
        if (n == 0) return (0, 0);
        int bestRun = 1, bestStart = 0;
        int run = 1, start = 0;
        for (int i = 1; i < n; i++)
        {
            if (double.IsFinite(values[i]) && double.IsFinite(values[i - 1])
                && Math.Abs(values[i] - values[i - 1]) <= epsilon)
            {
                run++;
            }
            else
            {
                run = 1;
                start = i;
            }
            if (run > bestRun)
            {
                bestRun = run;
                bestStart = start;
            }
        }
        return (bestRun, bestStart);
    }

    /// <summary>
    /// 对一段信号序列执行完整的数据质量评估：检测异常、记录原因、按指定方法计算处理后均值，
    /// 并给出是否允许有效判定。原始值始终保留在 <see cref="DataQualitySampleAssessment.RawValue"/>。
    /// 内部用 Span + 池化工作数组完成滤波与 MAD 计算，不修改调用方传入的原始数组。
    /// </summary>
    public static DataQualitySeriesResult ProcessSeries(
        DataQualitySeriesInput input,
        DataQualityOptions? options = null,
        string step = "",
        string stage = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var opt = (options ?? DataQualityOptions.Default).Normalized();

        ReadOnlySpan<double> values;
        if (input.Values is double[] valueArray)
        {
            values = valueArray;
        }
        else if (input.Values is List<double> valueList)
        {
            values = CollectionsMarshal.AsSpan(valueList);
        }
        else if (input.Values is { Count: > 0 } other)
        {
            var copy = new double[other.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = other[i];
            values = copy;
        }
        else
        {
            values = ReadOnlySpan<double>.Empty;
        }

        int n = values.Length;

        var sampleFlags = new DataQualityIssueFlags[n];
        var discarded = new bool[n];

        var seriesFlags = DataQualityIssueFlags.None;
        var alarms = new List<DataQualityAlarm>();

        // 1) 非有限值直接剔除
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                sampleFlags[i] |= DataQualityIssueFlags.NonFinite;
                discarded[i] = true;
            }
        }

        // 有限值一次遍历过滤到工作缓冲区：rawMean / 中位数 / 截尾平均 / 兜底 MAD 共用。
        double[]? rentedFinite = null;
        Span<double> finiteBuffer = n <= StackThreshold
            ? stackalloc double[n]
            : (rentedFinite = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        int finiteCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (double.IsFinite(values[i])) finiteBuffer[finiteCount++] = values[i];
        }
        ReadOnlySpan<double> finite = finiteBuffer[..finiteCount];

        double outputMedian = double.NaN;
        double outputTrimmed = double.NaN;
        if (finiteCount > 0)
            MedianAndTrimmedMeanOfSpan(finite, opt.TrimFraction, out outputMedian, out outputTrimmed);

        // 参考基线有限值一次遍历过滤（独立快照，不改写调用方数组）。
        int referenceTotal = input.ReferenceValues?.Count ?? 0;
        double[]? rentedReference = null;
        Span<double> referenceBuffer = referenceTotal <= StackThreshold
            ? stackalloc double[referenceTotal]
            : (rentedReference = ArrayPool<double>.Shared.Rent(referenceTotal)).AsSpan(0, referenceTotal);
        int referenceCount = 0;
        for (int i = 0; i < referenceTotal; i++)
        {
            double v = input.ReferenceValues![i];
            if (double.IsFinite(v)) referenceBuffer[referenceCount++] = v;
        }
        ReadOnlySpan<double> reference = referenceBuffer[..referenceCount];

        // 2) 中位数滤波（单点尖峰） + MAD 异常检测（离群点）；滤波结果用池化缓冲区，不单独占用堆数组
        double[]? rentedMedian = null;
        Span<double> medianFiltered = n <= StackThreshold
            ? stackalloc double[n]
            : (rentedMedian = ArrayPool<double>.Shared.Rent(n)).AsSpan(0, n);
        if (n > 0) MedianFilterInto(values, opt.MedianWindowSize, medianFiltered);

        double finiteMedian;
        double madScale = 1e-9;
        if (referenceCount >= 3)
        {
            finiteMedian = MedianOfSpan(reference);
            madScale = MadScaleOfSpan(reference, finiteMedian, opt);
        }
        else
        {
            finiteMedian = outputMedian;
            if (finiteCount > 0)
                madScale = MadScaleOfSpan(finite, finiteMedian, opt);
        }

        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(values[i])) continue;
            double score = Math.Abs(values[i] - finiteMedian) / madScale;
            if (score > opt.MadThreshold)
                sampleFlags[i] |= DataQualityIssueFlags.MadOutlier;

            if (double.IsFinite(medianFiltered[i])
                && Math.Abs(values[i] - medianFiltered[i]) > opt.MadThreshold * madScale)
            {
                sampleFlags[i] |= DataQualityIssueFlags.Spike;
            }
        }

        // 3) 时间戳检查：重复 / 过期 / 乱序
        if (input.Timestamps != null && input.Timestamps.Count == n)
        {
            for (int i = 1; i < n; i++)
            {
                double deltaMs = (input.Timestamps[i] - input.Timestamps[i - 1]).TotalMilliseconds;
                if (deltaMs < 0)
                {
                    sampleFlags[i] |= DataQualityIssueFlags.TimestampOutOfOrder;
                    discarded[i] = true;
                }
                else if (deltaMs <= opt.TimestampDuplicateWindowMs)
                {
                    sampleFlags[i] |= DataQualityIssueFlags.TimestampDuplicate;
                    discarded[i] = true;
                }
                else if (deltaMs > opt.TimestampStaleAfterMs)
                {
                    sampleFlags[i] |= DataQualityIssueFlags.TimestampStale;
                    discarded[i] = true;
                }
            }
        }

        // 4) 连续相同值检测（传感器冻结）
        bool timestampOrFiniteOnly = n > 0;
        for (int i = 0; i < n; i++)
        {
            bool timestampFlagged = i > 0
                && (sampleFlags[i] & (DataQualityIssueFlags.TimestampDuplicate
                    | DataQualityIssueFlags.TimestampStale
                    | DataQualityIssueFlags.TimestampOutOfOrder)) != 0;
            if (!double.IsFinite(values[i]) && !timestampFlagged)
            {
                timestampOrFiniteOnly = false;
                break;
            }
        }
        var (maxIdenticalRun, identicalStart) = LongestIdenticalRun(values, opt.IdenticalEpsilon);
        bool frozen = n > 0 && timestampOrFiniteOnly && maxIdenticalRun >= opt.MaxConsecutiveIdentical;
        if (frozen)
        {
            for (int i = identicalStart; i < Math.Min(n, identicalStart + maxIdenticalRun); i++)
                sampleFlags[i] |= DataQualityIssueFlags.SensorFrozen;
        }

        // 异常值标记为剔除；冻结样本默认仅报警（是否无效由选项/测试方法决定）
        int outlierCount = 0;
        for (int i = 0; i < n; i++)
        {
            if ((sampleFlags[i] & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0)
            {
                outlierCount++;
                discarded[i] = true;
            }
            if (frozen && opt.InvalidateOnFrozenSensor && (sampleFlags[i] & DataQualityIssueFlags.SensorFrozen) != 0)
                discarded[i] = true;
        }

        // 5) 连续异常样本计数：连续大量异常时停止有效判定
        int maxConsecutiveOutliers = 0;
        int consecutive = 0;
        for (int i = 0; i < n; i++)
        {
            if (discarded[i])
            {
                consecutive++;
                maxConsecutiveOutliers = Math.Max(maxConsecutiveOutliers, consecutive);
            }
            else
            {
                consecutive = 0;
            }
        }
        bool consecutiveExceeded = maxConsecutiveOutliers >= opt.MaxConsecutiveOutliers;
        if (consecutiveExceeded) seriesFlags |= DataQualityIssueFlags.ConsecutiveOutliers;
        if (frozen) seriesFlags |= DataQualityIssueFlags.SensorFrozen;

        // 6) 滑动标准差与线性回归斜率（基于未被剔除的样本，避免单个尖峰误触发稳定性报警）
        double[] acceptedBuffer = new double[n];
        int acceptedCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (!discarded[i] && double.IsFinite(values[i])) acceptedBuffer[acceptedCount++] = values[i];
        }
        ReadOnlySpan<double> accepted = acceptedBuffer.AsSpan(0, acceptedCount);
        double? rollingStdPct = null;
        double? slopePct = null;
        if (acceptedCount >= 2)
        {
            rollingStdPct = RollingStandardDeviationPctOfSpan(accepted, opt.RollingWindowSize);
            if (rollingStdPct > opt.RollingStdThresholdPct)
                seriesFlags |= DataQualityIssueFlags.RollingStdHigh;
        }
        if (acceptedCount >= 2)
        {
            slopePct = LinearRegressionSlopePctOfSpan(accepted);
            if (acceptedCount >= 3 && slopePct > opt.SlopeThresholdPctPerSample)
                seriesFlags |= DataQualityIssueFlags.Drift;
        }

        if (acceptedCount < opt.MinValidSamples)
            seriesFlags |= DataQualityIssueFlags.InsufficientValidSamples;

        for (int i = 0; i < n; i++)
            seriesFlags |= sampleFlags[i];

        bool validJudgement = true;
        string invalidReason = string.Empty;
        if (consecutiveExceeded)
        {
            validJudgement = false;
            invalidReason = $"{DataQualityCodes.ConsecutiveOutliers}({maxConsecutiveOutliers})";
        }
        if (acceptedCount < opt.MinValidSamples)
        {
            validJudgement = false;
            invalidReason = string.IsNullOrEmpty(invalidReason)
                ? $"{DataQualityCodes.InsufficientValidSamples}({acceptedCount}<{opt.MinValidSamples})"
                : $"{invalidReason};{DataQualityCodes.InsufficientValidSamples}";
        }
        if (frozen && opt.InvalidateOnFrozenSensor)
        {
            validJudgement = false;
            invalidReason = string.IsNullOrEmpty(invalidReason)
                ? DataQualityCodes.SensorFrozen
                : $"{invalidReason};{DataQualityCodes.SensorFrozen}";
        }

        // 7) 按指定方法计算处理后均值
        double rawMean = finiteCount > 0 ? MeanOfSpan(finite) : double.NaN;
        double processedMean = rawMean;
        switch (opt.FormalMethod)
        {
            case DataQualityMethod.None:
                processedMean = rawMean;
                break;
            case DataQualityMethod.Mean:
            case DataQualityMethod.MadFilteredMean:
                processedMean = acceptedCount > 0 ? MeanOfSpan(accepted) : double.NaN;
                break;
            case DataQualityMethod.Median:
                processedMean = acceptedCount > 0 ? MedianOfSpan(accepted) : double.NaN;
                break;
            case DataQualityMethod.TrimmedMean:
                processedMean = acceptedCount > 0 ? TrimmedMeanOfSpan(accepted, opt.TrimFraction) : double.NaN;
                break;
        }

        // 8) 逐样本评估结果（原始值、处理后值、原因）
        var samples = new DataQualitySampleAssessment[n];
        var processedValues = new double[n];
        for (int i = 0; i < n; i++)
        {
            double filtered = double.IsFinite(medianFiltered[i]) ? medianFiltered[i] : values[i];
            double processed = discarded[i] ? filtered : values[i];
            processedValues[i] = processed;
            double? madScore = double.IsFinite(values[i])
                ? Math.Abs(values[i] - finiteMedian) / madScale
                : null;
            string reason = BuildReason(sampleFlags[i], madScore);
            bool isOutlier = (sampleFlags[i] & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0;
            samples[i] = new DataQualitySampleAssessment(
                input.Signal,
                i + 1,
                values[i],
                processed,
                double.IsFinite(medianFiltered[i]) ? medianFiltered[i] : null,
                madScore,
                isOutlier,
                discarded[i],
                sampleFlags[i],
                reason);
        }

        // 9) 生成报警（对应测试事件与界面提示）
        AddSeriesAlarms(alarms, input.Signal, step, stage, sampleFlags, seriesFlags,
            opt, outlierCount, maxConsecutiveOutliers, maxIdenticalRun, rollingStdPct, slopePct);

        double[] acceptedValues;
        if (acceptedCount == 0) acceptedValues = Array.Empty<double>();
        else if (acceptedCount == n) acceptedValues = acceptedBuffer;
        else acceptedValues = acceptedBuffer.AsSpan(0, acceptedCount).ToArray();

        var result = new DataQualitySeriesResult
        {
            Signal = input.Signal,
            Step = step,
            Stage = stage,
            Method = opt.FormalMethod.ToString(),
            SampleCount = n,
            AcceptedCount = acceptedCount,
            RejectedCount = n - acceptedCount,
            RawMean = rawMean,
            ProcessedMean = processedMean,
            Median = outputMedian,
            TrimmedMean = outputTrimmed,
            MadScale = finiteCount > 0 ? madScale : null,
            RollingStdPct = rollingStdPct,
            SlopePctPerSample = slopePct,
            MaxConsecutiveOutliers = maxConsecutiveOutliers,
            MaxConsecutiveIdentical = maxIdenticalRun,
            HasFrozenSensor = frozen,
            IsValidJudgement = validJudgement,
            InvalidReason = invalidReason,
            IssueFlags = seriesFlags == DataQualityIssueFlags.None ? string.Empty : seriesFlags.ToString(),
            Alarms = alarms,
            Samples = samples,
            AcceptedValues = acceptedValues,
            ProcessedValues = processedValues
        };

        if (rentedFinite != null) ArrayPool<double>.Shared.Return(rentedFinite);
        if (rentedReference != null) ArrayPool<double>.Shared.Return(rentedReference);
        if (rentedMedian != null) ArrayPool<double>.Shared.Return(rentedMedian);
        return result;
    }

    private static double MeanOfSpan(ReadOnlySpan<double> values)
    {
        if (values.Length == 0) return 0;
        double sum = 0;
        for (int i = 0; i < values.Length; i++) sum += values[i];
        return sum / values.Length;
    }

    private static double RollingStandardDeviationPctOfSpan(ReadOnlySpan<double> values, int windowSize)
    {
        if (values.Length < 2) return 0;
        int w = Math.Max(2, windowSize);
        int start = Math.Max(0, values.Length - w);
        return StandardDeviationPctOfSpan(values[start..]);
    }

    private static string BuildReason(DataQualityIssueFlags flags, double? madScore)
    {
        if (flags == DataQualityIssueFlags.None) return string.Empty;
        var parts = new List<string>(4);
        if ((flags & DataQualityIssueFlags.NonFinite) != 0) parts.Add(DataQualityCodes.NonFinite);
        if ((flags & DataQualityIssueFlags.Spike) != 0) parts.Add(DataQualityCodes.Spike);
        if ((flags & DataQualityIssueFlags.MadOutlier) != 0)
            parts.Add(madScore.HasValue
                ? $"{DataQualityCodes.MadOutlier}(z={madScore.Value:0.##})"
                : DataQualityCodes.MadOutlier);
        if ((flags & DataQualityIssueFlags.TimestampDuplicate) != 0) parts.Add(DataQualityCodes.TimestampDuplicate);
        if ((flags & DataQualityIssueFlags.TimestampStale) != 0) parts.Add(DataQualityCodes.TimestampStale);
        if ((flags & DataQualityIssueFlags.TimestampOutOfOrder) != 0) parts.Add(DataQualityCodes.TimestampOutOfOrder);
        if ((flags & DataQualityIssueFlags.SensorFrozen) != 0) parts.Add(DataQualityCodes.SensorFrozen);
        if ((flags & DataQualityIssueFlags.RollingStdHigh) != 0) parts.Add(DataQualityCodes.RollingStdHigh);
        if ((flags & DataQualityIssueFlags.Drift) != 0) parts.Add(DataQualityCodes.Drift);
        return string.Join(';', parts);
    }

    private static void AddSeriesAlarms(
        List<DataQualityAlarm> alarms,
        string signal,
        string step,
        string stage,
        DataQualityIssueFlags[] sampleFlags,
        DataQualityIssueFlags seriesFlags,
        DataQualityOptions opt,
        int outlierCount,
        int maxConsecutiveOutliers,
        int maxIdenticalRun,
        double? rollingStdPct,
        double? slopePct)
    {
        const DataQualityIssueFlags outlierMask = DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier;
        if (outlierCount > 0)
        {
            int firstIndex = -1;
            int rejected = 0;
            for (int i = 0; i < sampleFlags.Length; i++)
            {
                if ((sampleFlags[i] & outlierMask) == 0) continue;
                if (firstIndex < 0) firstIndex = i;
                rejected++;
            }
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.OutlierDetected, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Detected {outlierCount} outlier(s) in {signal}.",
                $"count={outlierCount}, rejected={rejected}",
                firstIndex + 1));
        }
        if ((seriesFlags & DataQualityIssueFlags.ConsecutiveOutliers) != 0)
        {
            int firstSeq = FindFirstConsecutiveDiscard(sampleFlags, opt.MaxConsecutiveOutliers);
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.ConsecutiveOutliers, signal, step, stage,
                DataQualityCodes.SeverityCritical,
                $"Consecutive outliers reached {maxConsecutiveOutliers} in {signal}; valid judgement stopped.",
                $"maxConsecutive={maxConsecutiveOutliers}, threshold={opt.MaxConsecutiveOutliers}",
                firstSeq));
        }
        if ((seriesFlags & DataQualityIssueFlags.SensorFrozen) != 0)
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.SensorFrozen, signal, step, stage,
                DataQualityCodes.SeverityCritical,
                $"Sensor frozen: {signal} repeated {maxIdenticalRun} identical samples.",
                $"maxIdenticalRun={maxIdenticalRun}, threshold={opt.MaxConsecutiveIdentical}"));
        }
        if (rollingStdPct.HasValue && (seriesFlags & DataQualityIssueFlags.RollingStdHigh) != 0)
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.RollingStdHigh, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Rolling standard deviation {rollingStdPct:0.###}% exceeds {opt.RollingStdThresholdPct:0.###}% in {signal}.",
                $"rollingStdPct={rollingStdPct:0.###}, thresholdPct={opt.RollingStdThresholdPct:0.###}, window={opt.RollingWindowSize}"));
        }
        if (slopePct.HasValue && (seriesFlags & DataQualityIssueFlags.Drift) != 0)
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.Drift, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Linear regression drift {slopePct:0.###}%/sample exceeds {opt.SlopeThresholdPctPerSample:0.###}%/sample in {signal}.",
                $"slopePctPerSample={slopePct:0.###}, thresholdPct={opt.SlopeThresholdPctPerSample:0.###}"));
        }
        AddTimestampAlarm(alarms, signal, step, stage, sampleFlags, DataQualityIssueFlags.TimestampDuplicate,
            DataQualityCodes.TimestampDuplicate, "Duplicate timestamp detected");
        AddTimestampAlarm(alarms, signal, step, stage, sampleFlags, DataQualityIssueFlags.TimestampStale,
            DataQualityCodes.TimestampStale, "Stale timestamp detected");
        AddTimestampAlarm(alarms, signal, step, stage, sampleFlags, DataQualityIssueFlags.TimestampOutOfOrder,
            DataQualityCodes.TimestampOutOfOrder, "Out-of-order timestamp detected");
        bool hasNonFinite = false;
        for (int i = 0; i < sampleFlags.Length; i++)
        {
            if ((sampleFlags[i] & DataQualityIssueFlags.NonFinite) != 0)
            {
                hasNonFinite = true;
                break;
            }
        }
        if (hasNonFinite)
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.NonFinite, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Non-finite sample value detected in {signal}.",
                "NaN/Infinity rejected"));
        }
        if ((seriesFlags & DataQualityIssueFlags.InsufficientValidSamples) != 0)
        {
            const DataQualityIssueFlags rejectedMask =
                DataQualityIssueFlags.NonFinite | DataQualityIssueFlags.Spike
                | DataQualityIssueFlags.MadOutlier | DataQualityIssueFlags.TimestampDuplicate
                | DataQualityIssueFlags.TimestampStale | DataQualityIssueFlags.TimestampOutOfOrder;
            int valid = 0;
            for (int i = 0; i < sampleFlags.Length; i++)
            {
                if ((sampleFlags[i] & rejectedMask) == 0) valid++;
            }
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.InsufficientValidSamples, signal, step, stage,
                DataQualityCodes.SeverityCritical,
                $"Insufficient valid samples in {signal}; valid judgement stopped.",
                $"valid={valid}, min={opt.MinValidSamples}"));
        }
    }

    private static void AddTimestampAlarm(
        List<DataQualityAlarm> alarms,
        string signal,
        string step,
        string stage,
        DataQualityIssueFlags[] sampleFlags,
        DataQualityIssueFlags flag,
        string code,
        string message)
    {
        int index = -1;
        for (int i = 0; i < sampleFlags.Length; i++)
        {
            if ((sampleFlags[i] & flag) != 0)
            {
                index = i;
                break;
            }
        }
        if (index < 0) return;
        alarms.Add(new DataQualityAlarm(
            code, signal, step, stage, DataQualityCodes.SeverityWarning,
            $"{message} in {signal} at sample {index + 1}.",
            $"{flag}", index + 1));
    }

    private static int FindFirstConsecutiveDiscard(DataQualityIssueFlags[] flags, int threshold)
    {
        const DataQualityIssueFlags badMask =
            DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier
            | DataQualityIssueFlags.NonFinite | DataQualityIssueFlags.TimestampDuplicate
            | DataQualityIssueFlags.TimestampStale | DataQualityIssueFlags.TimestampOutOfOrder;
        int run = 0;
        for (int i = 0; i < flags.Length; i++)
        {
            bool bad = (flags[i] & badMask) != 0;
            run = bad ? run + 1 : 0;
            if (run >= threshold) return i - run + 2;
        }
        return 1;
    }
}

/// <summary>
/// 在线采样质量监视器：用于稳定等待与环境传感器采样过程中的实时检测
/// （时间戳重复/过期/乱序、连续相同值冻结、滑动标准差与漂移）。只在状态进入异常时报警一次，
/// 避免每个采样点都重复刷报警。
/// 每通道用固定容量环形缓冲区保存最近的有限值，窗口统计共用一次副本，避免每次观察分配临时数组。
/// </summary>
public sealed class DataQualityStreamMonitor
{
    private const int StackThreshold = 256;

    private sealed class ChannelState
    {
        public ChannelState(int capacity)
        {
            Ring = new double[Math.Max(1, capacity)];
        }

        public double[] Ring { get; }
        public int WriteIndex { get; set; }
        public int Count { get; set; }
        public double? LastValue { get; set; }
        public DateTimeOffset? LastTimestamp { get; set; }
        public int IdenticalRun { get; set; }
        public bool FreezeAlarmed { get; set; }
        public bool StdAlarmed { get; set; }
        public bool DriftAlarmed { get; set; }
        public string? LastTimestampIssue { get; set; }

        public void Add(double value)
        {
            Ring[WriteIndex] = value;
            WriteIndex++;
            if (WriteIndex >= Ring.Length) WriteIndex = 0;
            if (Count < Ring.Length) Count++;
        }

        /// <summary>复制最近 maxCount 个值（按时间从旧到新）到目标缓冲区，单次遍历。</summary>
        public void CopyLast(int maxCount, Span<double> destination)
        {
            int count = Math.Min(maxCount, Count);
            if (count == 0) return;
            int start = Count == Ring.Length ? WriteIndex : 0;
            int skip = Count - count;
            int length = Ring.Length;
            for (int i = 0; i < count; i++)
                destination[i] = Ring[(start + skip + i) % length];
        }

        /// <summary>独立快照：返回后与环形缓冲区互不影响。</summary>
        public double[] Snapshot()
        {
            var result = new double[Count];
            if (Count > 0) CopyLast(Count, result);
            return result;
        }
    }

    private readonly DataQualityOptions _options;
    private readonly string _step;
    private readonly string _stage;
    private readonly int _keepCapacity;
    private readonly Dictionary<string, ChannelState> _channels = new(StringComparer.OrdinalIgnoreCase);

    public DataQualityStreamMonitor(DataQualityOptions? options = null, string step = "", string stage = "")
    {
        _options = (options ?? DataQualityOptions.Default).Normalized();
        _step = step;
        _stage = stage;
        _keepCapacity = Math.Max(_options.RollingWindowSize * 4, 50);
    }

    public DataQualityOptions Options => _options;

    public DataQualityObservation Observe(string signal, double value, DateTimeOffset timestamp, long elapsedMs = 0)
    {
        if (!_channels.TryGetValue(signal, out var ch))
        {
            ch = new ChannelState(_keepCapacity);
            _channels[signal] = ch;
        }

        var issues = DataQualityIssueFlags.None;
        var alarms = new List<DataQualityAlarm>();
        int sequence = ch.Count + 1;

        if (!double.IsFinite(value))
        {
            issues |= DataQualityIssueFlags.NonFinite;
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.NonFinite, signal, _step, _stage,
                DataQualityCodes.SeverityWarning,
                $"Non-finite sample value in {signal}.", "NaN/Infinity", sequence));
        }

        if (ch.LastTimestamp.HasValue)
        {
            double deltaMs = (timestamp - ch.LastTimestamp.Value).TotalMilliseconds;
            string? code = null;
            if (deltaMs < 0)
            {
                issues |= DataQualityIssueFlags.TimestampOutOfOrder;
                code = DataQualityCodes.TimestampOutOfOrder;
            }
            else if (deltaMs <= _options.TimestampDuplicateWindowMs)
            {
                issues |= DataQualityIssueFlags.TimestampDuplicate;
                code = DataQualityCodes.TimestampDuplicate;
            }
            else if (deltaMs > _options.TimestampStaleAfterMs)
            {
                issues |= DataQualityIssueFlags.TimestampStale;
                code = DataQualityCodes.TimestampStale;
            }

            if (code != null && !string.Equals(ch.LastTimestampIssue, code, StringComparison.Ordinal))
            {
                alarms.Add(new DataQualityAlarm(
                    code, signal, _step, _stage, DataQualityCodes.SeverityWarning,
                    $"{code} detected in {signal} (delta={deltaMs:0} ms).",
                    $"deltaMs={deltaMs:0}", sequence));
            }
            ch.LastTimestampIssue = code;
        }
        ch.LastTimestamp = timestamp;

        if (ch.LastValue.HasValue && double.IsFinite(value)
            && Math.Abs(value - ch.LastValue.Value) <= _options.IdenticalEpsilon)
        {
            ch.IdenticalRun++;
        }
        else
        {
            ch.IdenticalRun = 1;
            ch.FreezeAlarmed = false;
        }
        ch.LastValue = value;

        if (double.IsFinite(value))
            ch.Add(value);

        if (ch.IdenticalRun >= _options.MaxConsecutiveIdentical)
        {
            issues |= DataQualityIssueFlags.SensorFrozen;
            if (!ch.FreezeAlarmed)
            {
                ch.FreezeAlarmed = true;
                alarms.Add(new DataQualityAlarm(
                    DataQualityCodes.SensorFrozen, signal, _step, _stage,
                    DataQualityCodes.SeverityCritical,
                    $"Sensor frozen: {signal} repeated {ch.IdenticalRun} identical samples.",
                    $"identicalRun={ch.IdenticalRun}, threshold={_options.MaxConsecutiveIdentical}",
                    sequence));
            }
        }

        double? rollingStdPct = null;
        double? slopePct = null;
        int stdWindow = _options.RollingWindowSize;
        int slopeWindow = Math.Max(3, stdWindow);
        bool needStd = ch.Count >= stdWindow;
        bool needSlope = ch.Count >= slopeWindow;
        if (needStd || needSlope)
        {
            int copyCount = Math.Min(ch.Count, Math.Max(stdWindow, slopeWindow));
            double[]? rented = null;
            Span<double> window = copyCount <= StackThreshold
                ? stackalloc double[copyCount]
                : (rented = ArrayPool<double>.Shared.Rent(copyCount)).AsSpan(0, copyCount);
            ch.CopyLast(copyCount, window);

            if (needStd && needSlope && stdWindow == slopeWindow)
            {
                // 同一通道同一窗口只复制一次，均值/方差/斜率共享同一份窗口数据。
                DataQualityProcessor.ComputeWindowStdAndSlopePct(
                    window, out double stdValue, out double slopeValue);
                rollingStdPct = stdValue;
                slopePct = slopeValue;
            }
            else
            {
                if (needStd)
                {
                    var stdSpan = copyCount > stdWindow ? window[^stdWindow..] : window;
                    rollingStdPct = DataQualityProcessor.StandardDeviationPct(stdSpan);
                }
                if (needSlope)
                {
                    var slopeSpan = copyCount > slopeWindow ? window[^slopeWindow..] : window;
                    slopePct = DataQualityProcessor.LinearRegressionSlopePct(slopeSpan);
                }
            }
            if (rented != null) ArrayPool<double>.Shared.Return(rented);
        }

        if (rollingStdPct.HasValue)
        {
            if (rollingStdPct > _options.RollingStdThresholdPct)
            {
                issues |= DataQualityIssueFlags.RollingStdHigh;
                if (!ch.StdAlarmed)
                {
                    ch.StdAlarmed = true;
                    alarms.Add(new DataQualityAlarm(
                        DataQualityCodes.RollingStdHigh, signal, _step, _stage,
                        DataQualityCodes.SeverityWarning,
                        $"Rolling standard deviation {rollingStdPct:0.###}% exceeds threshold in {signal}.",
                        $"rollingStdPct={rollingStdPct:0.###}, window={_options.RollingWindowSize}",
                        sequence));
                }
            }
            else
            {
                ch.StdAlarmed = false;
            }
        }

        if (slopePct.HasValue)
        {
            if (slopePct > _options.SlopeThresholdPctPerSample)
            {
                issues |= DataQualityIssueFlags.Drift;
                if (!ch.DriftAlarmed)
                {
                    ch.DriftAlarmed = true;
                    alarms.Add(new DataQualityAlarm(
                        DataQualityCodes.Drift, signal, _step, _stage,
                        DataQualityCodes.SeverityWarning,
                        $"Linear drift {slopePct:0.###}%/sample exceeds threshold in {signal}.",
                        $"slopePctPerSample={slopePct:0.###}",
                        sequence));
                }
            }
            else
            {
                ch.DriftAlarmed = false;
            }
        }

        return new DataQualityObservation(signal, sequence, value, issues, ch.IdenticalRun,
            rollingStdPct, slopePct, alarms);
    }

    /// <summary>
    /// 返回该信号最近观察到的有限值独立快照（按时间从旧到新），供正式采样阶段作为参考基线。
    /// 快照与内部环形缓冲区隔离，正式采样阶段的新观测不会改写已有基线数组内容。
    /// </summary>
    public double[] GetObservedValues(string signal)
        => _channels.TryGetValue(signal, out var ch) ? ch.Snapshot() : Array.Empty<double>();
}

/// <summary>数据质量报告的 JSON 读写（枚举按字符串落库，便于人工阅读与追溯）。</summary>
public static class DataQualityReportJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(DataQualityReport? report)
        => report == null ? string.Empty : JsonSerializer.Serialize(report, Options);

    public static DataQualityReport? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<DataQualityReport>(json, Options);
        }
        catch
        {
            return null;
        }
    }
}
