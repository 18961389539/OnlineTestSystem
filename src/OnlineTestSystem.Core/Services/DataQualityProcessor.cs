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
    /// <summary>中位数。</summary>
    public static double Median(IReadOnlyList<double> values)
    {
        if (values == null || values.Count == 0) return double.NaN;
        var sorted = values.ToArray();
        Array.Sort(sorted);
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    /// <summary>
    /// 中位数滤波：窗口内取中位数，用于抑制单点尖峰。
    /// 边界处使用最近的完整窗口，避免末端尖峰因窗口缩小而被漏掉。
    /// </summary>
    public static double[] MedianFilter(IReadOnlyList<double> values, int windowSize)
    {
        var source = values ?? Array.Empty<double>();
        var result = new double[source.Count];
        if (source.Count == 0) return result;

        int w = Math.Clamp(windowSize, 1, source.Count);
        if (w % 2 == 0 && w > 1) w--;
        int half = w / 2;

        for (int i = 0; i < source.Count; i++)
        {
            int start = Math.Clamp(i - half, 0, source.Count - w);
            var buffer = new double[w];
            for (int j = 0; j < w; j++) buffer[j] = source[start + j];
            Array.Sort(buffer);
            result[i] = w % 2 == 1 ? buffer[w / 2] : (buffer[w / 2 - 1] + buffer[w / 2]) / 2.0;
        }
        return result;
    }

    /// <summary>截尾平均：排序后两端各去掉 <paramref name="trimFraction"/> 比例后取平均。</summary>
    public static double TrimmedMean(IReadOnlyList<double> values, double trimFraction)
    {
        if (values == null || values.Count == 0) return double.NaN;
        var sorted = values.ToArray();
        Array.Sort(sorted);
        int n = sorted.Length;
        int k = (int)Math.Floor(n * Math.Clamp(trimFraction, 0, 0.49));
        while (k > 0 && n - 2 * k < 1) k--;
        int count = n - 2 * k;
        double sum = 0;
        for (int i = k; i < k + count; i++) sum += sorted[i];
        return sum / count;
    }

    /// <summary>MAD（绝对中位差）。</summary>
    public static double Mad(IReadOnlyList<double> values, double? median = null)
    {
        if (values == null || values.Count == 0) return double.NaN;
        double med = median ?? Median(values);
        var deviations = new double[values.Count];
        for (int i = 0; i < values.Count; i++)
            deviations[i] = Math.Abs(values[i] - med);
        return Median(deviations);
    }

    /// <summary>MAD 修正 z 分数使用的稳健尺度，带相对中位数的下限防止恒定时除零。</summary>
    public static double MadScale(IReadOnlyList<double> values, double median, DataQualityOptions options)
    {
        var opt = options.Normalized();
        double mad = Mad(values, median);
        double raw = double.IsFinite(mad) ? mad * opt.MadScaleFactor : 0;
        double floor = Math.Max(1e-9, Math.Abs(median) * opt.MadRelativeFloor);
        return Math.Max(raw, floor);
    }

    /// <summary>MAD 异常检测：返回每个点是否为离群点。</summary>
    public static bool[] DetectMadOutliers(IReadOnlyList<double> values, DataQualityOptions? options = null)
    {
        var opt = (options ?? DataQualityOptions.Default).Normalized();
        var source = values ?? Array.Empty<double>();
        int n = source.Count;
        var flags = new bool[n];
        if (n == 0) return flags;

        var finite = source.Where(double.IsFinite).ToArray();
        if (finite.Length == 0) return flags;
        double median = Median(finite);
        double scale = MadScale(finite, median, opt);
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(source[i])) continue;
            flags[i] = Math.Abs(source[i] - median) / scale > opt.MadThreshold;
        }
        return flags;
    }

    /// <summary>滑动标准差（相对均值的百分比，取序列最后一个窗口）。</summary>
    public static double RollingStandardDeviationPct(IReadOnlyList<double> values, int windowSize)
    {
        if (values == null || values.Count < 2) return 0;
        int w = Math.Max(2, windowSize);
        int start = Math.Max(0, values.Count - w);
        var buffer = new double[values.Count - start];
        for (int i = start; i < values.Count; i++) buffer[i - start] = values[i];
        return StandardDeviationPct(buffer);
    }

    /// <summary>一段数据的标准差相对均值的百分比（总体标准差）。</summary>
    public static double StandardDeviationPct(IReadOnlyList<double> values)
    {
        if (values == null || values.Count < 2) return 0;
        double mean = values.Average();
        double variance = values.Sum(v => (v - mean) * (v - mean)) / values.Count;
        double std = Math.Sqrt(variance);
        if (Math.Abs(mean) < 1e-9) return std <= 1e-9 ? 0 : 100.0;
        return std / Math.Abs(mean) * 100.0;
    }

    /// <summary>最小二乘线性回归斜率（以样本序号为自变量，每个样本的变化量）。</summary>
    public static double LinearRegressionSlope(IReadOnlyList<double> values)
    {
        var source = values ?? Array.Empty<double>();
        int n = source.Count;
        if (n < 2) return 0;
        double xMean = (n - 1) / 2.0;
        double yMean = source.Average();
        double numerator = 0;
        double denominator = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = i - xMean;
            numerator += dx * (source[i] - yMean);
            denominator += dx * dx;
        }
        return denominator > 0 ? numerator / denominator : 0;
    }

    /// <summary>线性回归斜率相对均值的百分比（每个样本变化百分比）。</summary>
    public static double LinearRegressionSlopePct(IReadOnlyList<double> values)
    {
        if (values == null || values.Count < 2) return 0;
        double slope = LinearRegressionSlope(values);
        double mean = values.Average();
        if (Math.Abs(mean) < 1e-9) return Math.Abs(slope) <= 1e-9 ? 0 : 100.0;
        return Math.Abs(slope) / Math.Abs(mean) * 100.0;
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

    /// <summary>
    /// 对一段信号序列执行完整的数据质量评估：检测异常、记录原因、按指定方法计算处理后均值，
    /// 并给出是否允许有效判定。原始值始终保留在 <see cref="DataQualitySampleAssessment.RawValue"/>。
    /// </summary>
    public static DataQualitySeriesResult ProcessSeries(
        DataQualitySeriesInput input,
        DataQualityOptions? options = null,
        string step = "",
        string stage = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var opt = (options ?? DataQualityOptions.Default).Normalized();
        var values = input.Values?.ToArray() ?? Array.Empty<double>();
        int n = values.Length;

        var sampleFlags = new DataQualityIssueFlags[n];
        var discarded = new bool[n];
        var madScores = new double?[n];
        var reasons = new string[n];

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

        // 2) 中位数滤波（单点尖峰） + MAD 异常检测（离群点）
        double[] medianFiltered = MedianFilter(values, opt.MedianWindowSize);
        var reference = input.ReferenceValues?.Where(double.IsFinite).ToArray() ?? Array.Empty<double>();
        double finiteMedian = double.NaN;
        double madScale = 1e-9;
        if (reference.Length >= 3)
        {
            finiteMedian = Median(reference);
            madScale = MadScale(reference, finiteMedian, opt);
        }
        else
        {
            var finite = values.Where(double.IsFinite).ToArray();
            if (finite.Length > 0)
            {
                finiteMedian = Median(finite);
                madScale = MadScale(finite, finiteMedian, opt);
            }
        }

        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(values[i])) continue;
            double score = Math.Abs(values[i] - finiteMedian) / madScale;
            madScores[i] = score;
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
        bool timestampOrFiniteOnly = n > 0 && Enumerable.Range(0, n).All(i =>
            double.IsFinite(values[i])
            || (i > 0 && (sampleFlags[i] & (DataQualityIssueFlags.TimestampDuplicate
                | DataQualityIssueFlags.TimestampStale | DataQualityIssueFlags.TimestampOutOfOrder)) != 0));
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
        var accepted = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            if (!discarded[i] && double.IsFinite(values[i])) accepted.Add(values[i]);
        }
        double? rollingStdPct = null;
        double? slopePct = null;
        if (accepted.Count >= 2)
        {
            rollingStdPct = RollingStandardDeviationPct(accepted, opt.RollingWindowSize);
            if (rollingStdPct > opt.RollingStdThresholdPct)
                seriesFlags |= DataQualityIssueFlags.RollingStdHigh;
        }
        if (accepted.Count >= 2)
        {
            slopePct = LinearRegressionSlopePct(accepted);
            if (accepted.Count >= 3 && slopePct > opt.SlopeThresholdPctPerSample)
                seriesFlags |= DataQualityIssueFlags.Drift;
        }

        if (accepted.Count < opt.MinValidSamples)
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
        if (accepted.Count < opt.MinValidSamples)
        {
            validJudgement = false;
            invalidReason = string.IsNullOrEmpty(invalidReason)
                ? $"{DataQualityCodes.InsufficientValidSamples}({accepted.Count}<{opt.MinValidSamples})"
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
        var finiteAll = values.Where(double.IsFinite).ToArray();
        double rawMean = finiteAll.Length > 0 ? finiteAll.Average() : double.NaN;
        double processedMean = rawMean;
        switch (opt.FormalMethod)
        {
            case DataQualityMethod.None:
                processedMean = rawMean;
                break;
            case DataQualityMethod.Mean:
            case DataQualityMethod.MadFilteredMean:
                processedMean = accepted.Count > 0 ? accepted.Average() : double.NaN;
                break;
            case DataQualityMethod.Median:
                processedMean = accepted.Count > 0 ? Median(accepted) : double.NaN;
                break;
            case DataQualityMethod.TrimmedMean:
                processedMean = accepted.Count > 0 ? TrimmedMean(accepted, opt.TrimFraction) : double.NaN;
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
            string reason = BuildReason(sampleFlags[i], madScores[i]);
            reasons[i] = reason;
            bool isOutlier = (sampleFlags[i] & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0;
            samples[i] = new DataQualitySampleAssessment(
                input.Signal,
                i + 1,
                values[i],
                processed,
                double.IsFinite(medianFiltered[i]) ? medianFiltered[i] : null,
                madScores[i],
                isOutlier,
                discarded[i],
                sampleFlags[i],
                reason);
        }

        // 9) 生成报警（对应测试事件与界面提示）
        AddSeriesAlarms(alarms, input.Signal, step, stage, values, sampleFlags, seriesFlags,
            opt, outlierCount, maxConsecutiveOutliers, maxIdenticalRun, rollingStdPct, slopePct);

        return new DataQualitySeriesResult
        {
            Signal = input.Signal,
            Step = step,
            Stage = stage,
            Method = opt.FormalMethod.ToString(),
            SampleCount = n,
            AcceptedCount = accepted.Count,
            RejectedCount = n - accepted.Count,
            RawMean = rawMean,
            ProcessedMean = processedMean,
            Median = finiteAll.Length > 0 ? Median(finiteAll) : double.NaN,
            TrimmedMean = finiteAll.Length > 0 ? TrimmedMean(finiteAll, opt.TrimFraction) : double.NaN,
            MadScale = finiteAll.Length > 0 ? madScale : null,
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
            AcceptedValues = accepted.ToArray(),
            ProcessedValues = processedValues
        };
    }

    private static string BuildReason(DataQualityIssueFlags flags, double? madScore)
    {
        if (flags == DataQualityIssueFlags.None) return string.Empty;
        var parts = new List<string>(4);
        if (flags.HasFlag(DataQualityIssueFlags.NonFinite)) parts.Add(DataQualityCodes.NonFinite);
        if (flags.HasFlag(DataQualityIssueFlags.Spike)) parts.Add(DataQualityCodes.Spike);
        if (flags.HasFlag(DataQualityIssueFlags.MadOutlier))
            parts.Add(madScore.HasValue
                ? $"{DataQualityCodes.MadOutlier}(z={madScore.Value:0.##})"
                : DataQualityCodes.MadOutlier);
        if (flags.HasFlag(DataQualityIssueFlags.TimestampDuplicate)) parts.Add(DataQualityCodes.TimestampDuplicate);
        if (flags.HasFlag(DataQualityIssueFlags.TimestampStale)) parts.Add(DataQualityCodes.TimestampStale);
        if (flags.HasFlag(DataQualityIssueFlags.TimestampOutOfOrder)) parts.Add(DataQualityCodes.TimestampOutOfOrder);
        if (flags.HasFlag(DataQualityIssueFlags.SensorFrozen)) parts.Add(DataQualityCodes.SensorFrozen);
        if (flags.HasFlag(DataQualityIssueFlags.RollingStdHigh)) parts.Add(DataQualityCodes.RollingStdHigh);
        if (flags.HasFlag(DataQualityIssueFlags.Drift)) parts.Add(DataQualityCodes.Drift);
        return string.Join(';', parts);
    }

    private static void AddSeriesAlarms(
        List<DataQualityAlarm> alarms,
        string signal,
        string step,
        string stage,
        double[] values,
        DataQualityIssueFlags[] sampleFlags,
        DataQualityIssueFlags seriesFlags,
        DataQualityOptions opt,
        int outlierCount,
        int maxConsecutiveOutliers,
        int maxIdenticalRun,
        double? rollingStdPct,
        double? slopePct)
    {
        if (outlierCount > 0)
        {
            int firstSeq = Array.FindIndex(sampleFlags, f =>
                (f & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0) + 1;
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.OutlierDetected, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Detected {outlierCount} outlier(s) in {signal}.",
                $"count={outlierCount}, rejected={sampleFlags.Count(f => (f & (DataQualityIssueFlags.Spike | DataQualityIssueFlags.MadOutlier)) != 0)}",
                firstSeq));
        }
        if (seriesFlags.HasFlag(DataQualityIssueFlags.ConsecutiveOutliers))
        {
            int firstSeq = FindFirstConsecutiveDiscard(sampleFlags, opt.MaxConsecutiveOutliers);
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.ConsecutiveOutliers, signal, step, stage,
                DataQualityCodes.SeverityCritical,
                $"Consecutive outliers reached {maxConsecutiveOutliers} in {signal}; valid judgement stopped.",
                $"maxConsecutive={maxConsecutiveOutliers}, threshold={opt.MaxConsecutiveOutliers}",
                firstSeq));
        }
        if (seriesFlags.HasFlag(DataQualityIssueFlags.SensorFrozen))
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.SensorFrozen, signal, step, stage,
                DataQualityCodes.SeverityCritical,
                $"Sensor frozen: {signal} repeated {maxIdenticalRun} identical samples.",
                $"maxIdenticalRun={maxIdenticalRun}, threshold={opt.MaxConsecutiveIdentical}"));
        }
        if (rollingStdPct.HasValue && seriesFlags.HasFlag(DataQualityIssueFlags.RollingStdHigh))
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.RollingStdHigh, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Rolling standard deviation {rollingStdPct:0.###}% exceeds {opt.RollingStdThresholdPct:0.###}% in {signal}.",
                $"rollingStdPct={rollingStdPct:0.###}, thresholdPct={opt.RollingStdThresholdPct:0.###}, window={opt.RollingWindowSize}"));
        }
        if (slopePct.HasValue && seriesFlags.HasFlag(DataQualityIssueFlags.Drift))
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
        if (sampleFlags.Any(f => f.HasFlag(DataQualityIssueFlags.NonFinite)))
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.NonFinite, signal, step, stage,
                DataQualityCodes.SeverityWarning,
                $"Non-finite sample value detected in {signal}.",
                "NaN/Infinity rejected"));
        }
        if (seriesFlags.HasFlag(DataQualityIssueFlags.InsufficientValidSamples))
        {
            alarms.Add(new DataQualityAlarm(
                DataQualityCodes.InsufficientValidSamples, signal, step, stage,
                DataQualityCodes.SeverityCritical,
                $"Insufficient valid samples in {signal}; valid judgement stopped.",
                $"valid={sampleFlags.Count(f => !f.HasFlag(DataQualityIssueFlags.NonFinite)
                    && !f.HasFlag(DataQualityIssueFlags.Spike) && !f.HasFlag(DataQualityIssueFlags.MadOutlier)
                    && !f.HasFlag(DataQualityIssueFlags.TimestampDuplicate)
                    && !f.HasFlag(DataQualityIssueFlags.TimestampStale)
                    && !f.HasFlag(DataQualityIssueFlags.TimestampOutOfOrder))}, min={opt.MinValidSamples}"));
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
        int index = Array.FindIndex(sampleFlags, f => f.HasFlag(flag));
        if (index < 0) return;
        alarms.Add(new DataQualityAlarm(
            code, signal, step, stage, DataQualityCodes.SeverityWarning,
            $"{message} in {signal} at sample {index + 1}.",
            $"{flag}", index + 1));
    }

    private static int FindFirstConsecutiveDiscard(DataQualityIssueFlags[] flags, int threshold)
    {
        int run = 0;
        for (int i = 0; i < flags.Length; i++)
        {
            bool bad = flags[i].HasFlag(DataQualityIssueFlags.Spike)
                       || flags[i].HasFlag(DataQualityIssueFlags.MadOutlier)
                       || flags[i].HasFlag(DataQualityIssueFlags.NonFinite)
                       || flags[i].HasFlag(DataQualityIssueFlags.TimestampDuplicate)
                       || flags[i].HasFlag(DataQualityIssueFlags.TimestampStale)
                       || flags[i].HasFlag(DataQualityIssueFlags.TimestampOutOfOrder);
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
/// </summary>
public sealed class DataQualityStreamMonitor
{
    private sealed class ChannelState
    {
        public List<double> Recent { get; } = new();
        public double? LastValue { get; set; }
        public DateTimeOffset? LastTimestamp { get; set; }
        public int IdenticalRun { get; set; }
        public bool FreezeAlarmed { get; set; }
        public bool StdAlarmed { get; set; }
        public bool DriftAlarmed { get; set; }
        public string? LastTimestampIssue { get; set; }
    }

    private readonly DataQualityOptions _options;
    private readonly string _step;
    private readonly string _stage;
    private readonly Dictionary<string, ChannelState> _channels = new(StringComparer.OrdinalIgnoreCase);

    public DataQualityStreamMonitor(DataQualityOptions? options = null, string step = "", string stage = "")
    {
        _options = (options ?? DataQualityOptions.Default).Normalized();
        _step = step;
        _stage = stage;
    }

    public DataQualityOptions Options => _options;

    public DataQualityObservation Observe(string signal, double value, DateTimeOffset timestamp, long elapsedMs = 0)
    {
        if (!_channels.TryGetValue(signal, out var ch))
        {
            ch = new ChannelState();
            _channels[signal] = ch;
        }

        var issues = DataQualityIssueFlags.None;
        var alarms = new List<DataQualityAlarm>();
        int sequence = ch.Recent.Count + 1;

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
        {
            ch.Recent.Add(value);
            int keep = Math.Max(_options.RollingWindowSize * 4, 50);
            if (ch.Recent.Count > keep)
                ch.Recent.RemoveRange(0, ch.Recent.Count - keep);
        }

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
        if (ch.Recent.Count >= _options.RollingWindowSize)
        {
            var window = ch.Recent.Skip(ch.Recent.Count - _options.RollingWindowSize).ToArray();
            rollingStdPct = DataQualityProcessor.StandardDeviationPct(window);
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

        double? slopePct = null;
        if (ch.Recent.Count >= Math.Max(3, _options.RollingWindowSize))
        {
            var window = ch.Recent.Skip(ch.Recent.Count - Math.Max(3, _options.RollingWindowSize)).ToArray();
            slopePct = DataQualityProcessor.LinearRegressionSlopePct(window);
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

    /// <summary>返回该信号最近观察到的数值，供正式采样阶段作为参考基线。</summary>
    public IReadOnlyList<double> GetObservedValues(string signal)
        => _channels.TryGetValue(signal, out var ch) ? ch.Recent.ToArray() : Array.Empty<double>();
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
