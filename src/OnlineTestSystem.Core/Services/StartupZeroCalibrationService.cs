using System.Globalization;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>启动零点校准的阶段，供 Splash/日志展示进度。</summary>
public enum StartupZeroCalibrationPhase
{
    /// <summary>缩回四路堵孔气缸，让测压腔通大气。</summary>
    RetractingCylinders,
    /// <summary>等待压力表读数在大气基准稳定。</summary>
    WaitingAtmosphere,
    /// <summary>下发仪表内清零指令（CONST218A: PRESsure:ZERO）。</summary>
    Zeroing,
    /// <summary>清零后回读验证读数回到 0 附近。</summary>
    Verifying
}

public enum StartupZeroCalibrationOutcome
{
    Success,
    /// <summary>设备未连接，跳过（不视为失败）。</summary>
    Skipped,
    Failed
}

/// <summary>
/// 启动零点校准失败的结构化原因。界面据此显示本地化、可操作的提示，
/// 技术细节（<see cref="StartupZeroCalibrationResult.Message"/>）只进日志，不直接暴露给操作员。
/// </summary>
public enum StartupZeroCalibrationFailureReason
{
    None = 0,
    UnexpectedError,
    /// <summary>下发气缸缩回指令失败（通道见 <see cref="StartupZeroCalibrationResult.FailedChannel"/>）。</summary>
    CylinderRetractRejected,
    /// <summary>缩回指令已应答，但回读该通道仍为伸出（通道见 <see cref="StartupZeroCalibrationResult.FailedChannel"/>）。</summary>
    CylinderStillExtended,
    /// <summary>等待大气基准时读取压力表失败/无有效读数。</summary>
    PressureReadFailed,
    /// <summary>读数在超时时间内未稳定。</summary>
    ReadingNotStable,
    /// <summary>读数稳定但明显偏离大气压（腔内仍有真空/孔被堵），拒绝清零。</summary>
    ChamberNotAtAtmosphere,
    /// <summary>仪表内清零指令被拒绝或通信失败。</summary>
    ZeroCommandFailed,
    /// <summary>清零后回读压力失败。</summary>
    VerifyReadFailed,
    /// <summary>清零后回读仍超出允许偏差。</summary>
    VerifyOutOfTolerance
}

public sealed record StartupZeroCalibrationOptions
{
    /// <summary>两次读数之间的间隔（ms）。</summary>
    public int SampleIntervalMs { get; init; } = 200;

    /// <summary>判定"读数稳定"所需的连续样本数（至少 2）。</summary>
    public int StableSampleCount { get; init; } = 5;

    /// <summary>稳定窗口内允许的最大极差（kPa）。</summary>
    public double StabilityRangeKpa { get; init; } = 0.05;

    /// <summary>大气基准下允许的最大读数绝对值（kPa）；超过说明腔体仍有真空，拒绝清零。</summary>
    public double MaxAtmosphereReadingKpa { get; init; } = 1.0;

    /// <summary>等待读数稳定在大气基准的超时（ms）。</summary>
    public int StabilizeTimeoutMs { get; init; } = 8000;

    /// <summary>清零指令下发后的静置等待（ms），等模块完成内部修正再回读。</summary>
    public int PostZeroSettleMs { get; init; } = 400;

    /// <summary>清零后回读校验的样本数。</summary>
    public int VerifySampleCount { get; init; } = 3;

    /// <summary>清零后回读允许的最大偏差（kPa）。</summary>
    public double VerifyToleranceKpa { get; init; } = 0.05;
}

public sealed record StartupZeroCalibrationResult(
    StartupZeroCalibrationOutcome Outcome,
    string Message,
    double? MeanBeforeKpa = null,
    double? MeanAfterKpa = null,
    StartupZeroCalibrationFailureReason FailureReason = StartupZeroCalibrationFailureReason.None,
    int? FailedChannel = null)
{
    public bool Succeeded => Outcome == StartupZeroCalibrationOutcome.Success;

    public static StartupZeroCalibrationResult Skipped(string message)
        => new(StartupZeroCalibrationOutcome.Skipped, message);

    /// <summary>仅为兼容旧调用；新代码请传 <see cref="StartupZeroCalibrationFailureReason"/>。</summary>
    public static StartupZeroCalibrationResult Failed(string message, double? meanBeforeKpa = null, double? meanAfterKpa = null)
        => new(StartupZeroCalibrationOutcome.Failed, message, meanBeforeKpa, meanAfterKpa,
            StartupZeroCalibrationFailureReason.UnexpectedError);

    public static StartupZeroCalibrationResult Failed(
        StartupZeroCalibrationFailureReason reason,
        string message,
        double? meanBeforeKpa = null,
        double? meanAfterKpa = null,
        int? failedChannel = null)
        => new(StartupZeroCalibrationOutcome.Failed, message, meanBeforeKpa, meanAfterKpa, reason, failedChannel);
}

/// <summary>
/// 启动零点校准：四路堵孔气缸全部缩回（所有孔通大气）→ 等待压力表读数稳定在大气基准
/// → 下发仪表内清零 <c>PRESsure:ZERO</c> → 回读确认读数回到 0 附近。
/// <para>
/// 安全约束：读数未稳定、或稳定但明显偏离大气（腔内仍有真空/孔被堵/产品在吸）时，
/// <b>绝不</b>下发清零指令 —— 把残余真空当零点清零比不校准更危险。
/// 本服务只做纯逻辑编排（依赖接口），不直接访问 WPF 或数据库；清零留痕交给调用方写日志/审计。
/// </para>
/// </summary>
public sealed class StartupZeroCalibrationService
{
    private readonly StartupZeroCalibrationOptions _options;
    private readonly Func<int, CancellationToken, Task> _delay;

    public StartupZeroCalibrationService(
        StartupZeroCalibrationOptions? options = null,
        Func<int, CancellationToken, Task>? delay = null)
    {
        _options = options ?? new StartupZeroCalibrationOptions();
        _delay = delay ?? (static (ms, ct) => ms > 0 ? Task.Delay(ms, ct) : Task.CompletedTask);
    }

    public async Task<StartupZeroCalibrationResult> RunAsync(
        IIOController io,
        IPressureMeter pressure,
        IoChannelMapping mapping,
        Action<StartupZeroCalibrationPhase>? onPhase = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(io);
        ArgumentNullException.ThrowIfNull(pressure);
        ArgumentNullException.ThrowIfNull(mapping);

        try
        {
            return await RunCoreAsync(io, pressure, mapping, onPhase, log, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Startup zero calibration failed with exception: {ex.Message}");
            return StartupZeroCalibrationResult.Failed(
                StartupZeroCalibrationFailureReason.UnexpectedError,
                $"Unexpected error: {ex.Message}");
        }
    }

    private async Task<StartupZeroCalibrationResult> RunCoreAsync(
        IIOController io,
        IPressureMeter pressure,
        IoChannelMapping mapping,
        Action<StartupZeroCalibrationPhase>? onPhase,
        Action<string>? log,
        CancellationToken ct)
    {
        if (!io.IsConnected || !pressure.IsConnected)
        {
            string skipped = $"Startup zero calibration skipped: IO connected={io.IsConnected}, pressure connected={pressure.IsConnected}.";
            log?.Invoke(skipped);
            return StartupZeroCalibrationResult.Skipped(skipped);
        }

        // 1) 四路堵孔气缸全部缩回（通道 false = 缩回 = 该孔通气），让测压腔与大气连通。
        onPhase?.Invoke(StartupZeroCalibrationPhase.RetractingCylinders);
        int[] cylinders =
        {
            mapping.OpenCylinder,
            mapping.EtaCylinder,
            mapping.EtaCylinder2,
            mapping.EtaCylinder3
        };

        foreach (int channel in cylinders)
        {
            if (!await io.SetChannelAsync(channel, false, ct).ConfigureAwait(false))
            {
                return StartupZeroCalibrationResult.Failed(
                    StartupZeroCalibrationFailureReason.CylinderRetractRejected,
                    $"Cylinder channel Y{channel} retract failed.",
                    failedChannel: channel);
            }
        }
        log?.Invoke($"Retracted hole-blocking cylinders: Y{string.Join("/Y", cylinders)}.");

        // 回读确认四路均不再处于"伸出(=true)"，避免指令发了但继电器没释放。
        bool[]? outputs = await io.ReadOutputsAsync(ct).ConfigureAwait(false);
        if (outputs == null)
        {
            log?.Invoke("Output read-back unavailable; relying on SetChannel acknowledgements.");
        }
        else
        {
            foreach (int channel in cylinders)
            {
                if (channel >= 1 && channel <= outputs.Length && outputs[channel - 1])
                {
                    return StartupZeroCalibrationResult.Failed(
                        StartupZeroCalibrationFailureReason.CylinderStillExtended,
                        $"Cylinder channel Y{channel} is still extended after retract command.",
                        failedChannel: channel);
                }
            }
        }

        // 2) 等待读数在大气基准稳定：连续 StableSampleCount 个样本极差 <= 阈值，且 |均值| <= 合理上限。
        onPhase?.Invoke(StartupZeroCalibrationPhase.WaitingAtmosphere);
        int stableCount = Math.Max(2, _options.StableSampleCount);
        int interval = Math.Max(0, _options.SampleIntervalMs);
        int maxReads = Math.Max(stableCount, _options.StabilizeTimeoutMs / Math.Max(1, interval));
        var window = new Queue<double>(stableCount);
        double? lastMean = null;
        double? lastRange = null;
        bool stableButNotAtmosphere = false;

        for (int read = 0; read < maxReads; read++)
        {
            double? reading = await pressure.ReadPressureAsync(ct).ConfigureAwait(false);
            if (!reading.HasValue || !double.IsFinite(reading.Value))
            {
                return StartupZeroCalibrationResult.Failed(
                    StartupZeroCalibrationFailureReason.PressureReadFailed,
                    "Pressure reading failed while waiting for atmosphere.");
            }

            window.Enqueue(reading.Value);
            if (window.Count > stableCount) window.Dequeue();

            if (window.Count == stableCount)
            {
                double min = double.MaxValue, max = double.MinValue, sum = 0;
                foreach (double value in window)
                {
                    if (value < min) min = value;
                    if (value > max) max = value;
                    sum += value;
                }

                double mean = sum / stableCount;
                double range = max - min;
                lastMean = mean;
                lastRange = range;
                stableButNotAtmosphere = false;

                if (range <= _options.StabilityRangeKpa)
                {
                    if (Math.Abs(mean) <= _options.MaxAtmosphereReadingKpa)
                        break;

                    // 读数稳定但明显偏离大气：继续等残余真空泄掉，超时再判失败。
                    stableButNotAtmosphere = true;
                }
            }

            if (read < maxReads - 1)
                await _delay(interval, ct).ConfigureAwait(false);
        }

        if (lastMean == null
            || lastRange == null
            || lastRange.Value > _options.StabilityRangeKpa
            || Math.Abs(lastMean.Value) > _options.MaxAtmosphereReadingKpa)
        {
            if (stableButNotAtmosphere && lastMean.HasValue && lastRange.HasValue)
            {
                return StartupZeroCalibrationResult.Failed(
                    StartupZeroCalibrationFailureReason.ChamberNotAtAtmosphere,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Chamber is not at atmosphere: stable reading {lastMean.Value:F3} kPa exceeds {_options.MaxAtmosphereReadingKpa:F3} kPa (range {lastRange.Value:F3} kPa); zero command not sent."),
                    meanBeforeKpa: lastMean.Value);
            }

            if (lastMean.HasValue && lastRange.HasValue)
            {
                return StartupZeroCalibrationResult.Failed(
                    StartupZeroCalibrationFailureReason.ReadingNotStable,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Pressure reading did not stabilize within {_options.StabilizeTimeoutMs} ms (last mean {lastMean.Value:F3} kPa, range {lastRange.Value:F3} kPa > {_options.StabilityRangeKpa:F3} kPa); zero command not sent."),
                    meanBeforeKpa: lastMean.Value);
            }

            return StartupZeroCalibrationResult.Failed(
                StartupZeroCalibrationFailureReason.ReadingNotStable,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Pressure reading did not produce {stableCount} samples within {_options.StabilizeTimeoutMs} ms; zero command not sent."));
        }

        double meanBefore = lastMean.Value;
        log?.Invoke(string.Create(
            CultureInfo.InvariantCulture,
            $"Atmosphere baseline stable: mean {meanBefore:F3} kPa over {stableCount} samples (range {lastRange.Value:F3} kPa)."));

        // 3) 下发仪表内清零。
        onPhase?.Invoke(StartupZeroCalibrationPhase.Zeroing);
        PressureZeroResult zero = await pressure.ZeroModuleAsync(ct).ConfigureAwait(false);
        if (zero == null || !zero.Succeeded)
        {
            return StartupZeroCalibrationResult.Failed(
                StartupZeroCalibrationFailureReason.ZeroCommandFailed,
                $"Instrument zero command failed ({zero?.Outcome}): {zero?.Message}",
                meanBeforeKpa: meanBefore);
        }

        await _delay(Math.Max(0, _options.PostZeroSettleMs), ct).ConfigureAwait(false);

        // 4) 回读验证：清零后读数应回到 0 附近。
        onPhase?.Invoke(StartupZeroCalibrationPhase.Verifying);
        int verifyCount = Math.Max(1, _options.VerifySampleCount);
        double sumAfter = 0;
        for (int i = 0; i < verifyCount; i++)
        {
            double? reading = await pressure.ReadPressureAsync(ct).ConfigureAwait(false);
            if (!reading.HasValue || !double.IsFinite(reading.Value))
            {
                return StartupZeroCalibrationResult.Failed(
                    StartupZeroCalibrationFailureReason.VerifyReadFailed,
                    "Pressure read-back failed after zero command.", meanBefore);
            }

            sumAfter += reading.Value;
            if (i < verifyCount - 1)
                await _delay(interval, ct).ConfigureAwait(false);
        }

        double meanAfter = sumAfter / verifyCount;
        if (Math.Abs(meanAfter) > _options.VerifyToleranceKpa)
        {
            return StartupZeroCalibrationResult.Failed(
                StartupZeroCalibrationFailureReason.VerifyOutOfTolerance,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Read-back after zero is {meanAfter:F3} kPa, exceeding tolerance {_options.VerifyToleranceKpa:F3} kPa."),
                meanBefore,
                meanAfter);
        }

        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"Startup zero calibration succeeded: before {meanBefore:F3} kPa -> after {meanAfter:F3} kPa.");
        log?.Invoke(message);
        return new StartupZeroCalibrationResult(
            StartupZeroCalibrationOutcome.Success, message, meanBefore, meanAfter);
    }
}
