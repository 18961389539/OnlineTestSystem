using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的急停监视部分（partial 拆分）。
/// 监控运行期间由独立后台循环轮询 IO 卡急停输入（通道号见 <see cref="IoChannelMapping.EmergencyStop"/>）：
/// 输入变为 ON 视为急停按下：写日志、发布快照/通知宿主、中止正在运行的测试并切断全部输出；
/// 输入复位后解除锁定（不自动续测，需操作员重新启动）。
/// </summary>
public sealed partial class TestEngine
{
    private readonly object _activeTestGate = new();
    private CancellationTokenSource? _activeTestCts;
    private CancellationTokenSource? _emergencyStopCts;
    private Task? _emergencyStopTask;
    private int _emergencyStopActive;
    private DateTime _lastEmergencyStopReadErrorUtc = DateTime.MinValue;

    /// <summary>急停输入当前是否处于按下（有效）状态。</summary>
    public bool IsEmergencyStopActive => Volatile.Read(ref _emergencyStopActive) != 0;

    /// <summary>
    /// 急停输入状态翻转（true=按下，false=复位）。可能在后台线程触发，宿主负责切回 UI 线程。
    /// </summary>
    public event Action<bool>? EmergencyStopChanged;

    /// <summary>急停轮询周期：沿用安全相关周期（100~250ms），不允许被配置降频得更慢。</summary>
    private int ResolveEmergencyStopPollIntervalMs()
        => Math.Clamp(MonitorPolling.SafetyIntervalMs, 100, 250);

    private void StartEmergencyStopWatcher()
    {
        _emergencyStopCts = new CancellationTokenSource();
        _emergencyStopTask = Task.Run(() => EmergencyStopLoopAsync(_emergencyStopCts.Token));
    }

    private void CancelEmergencyStopWatcher()
    {
        try { _emergencyStopCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task StopEmergencyStopWatcherAsync()
    {
        if (_emergencyStopCts == null) return;

        CancelEmergencyStopWatcher();
        if (_emergencyStopTask != null)
        {
            try
            {
                await _emergencyStopTask.WaitAsync(MonitorStopTimeout).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (TimeoutException)
            {
                LogMessage?.Invoke("[Safety] Emergency-stop watcher stop timed out; input polling may still be finishing.");
            }
            _emergencyStopTask = null;
        }
        _emergencyStopCts.Dispose();
        _emergencyStopCts = null;
    }

    private async Task EmergencyStopLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollEmergencyStopOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // 读取失败按 30 秒合并日志，避免串口异常时刷屏；读不到输入时保持上一状态，不误触发。
                DateTime now = DateTime.UtcNow;
                if (now - _lastEmergencyStopReadErrorUtc >= TimeSpan.FromSeconds(30))
                {
                    _lastEmergencyStopReadErrorUtc = now;
                    LogMessage?.Invoke($"[Safety] Emergency stop input read failed: {ex.Message}");
                }
            }

            try
            {
                await Task.Delay(ResolveEmergencyStopPollIntervalMs(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task PollEmergencyStopOnceAsync(CancellationToken ct)
    {
        if (!_io.IsConnected) return;

        bool[]? inputs = await _io.ReadInputsAsync(ct).ConfigureAwait(false);
        if (inputs == null) return;

        int channel = _ioMap.EmergencyStop;
        if (channel < 1 || channel > inputs.Length) return;

        // 与设备调试页显示口径一致：输入 ON（true）视为急停按下。
        bool active = inputs[channel - 1];
        await HandleEmergencyStopTransitionAsync(active, channel).ConfigureAwait(false);
    }

    private async Task HandleEmergencyStopTransitionAsync(bool active, int channel)
    {
        bool wasActive = Interlocked.Exchange(ref _emergencyStopActive, active ? 1 : 0) != 0;
        if (active == wasActive) return;

        if (active)
        {
            Interlocked.Exchange(ref _startRequested, 0);
            bool testing = IsTesting;
            LogMessage?.Invoke(
                $"[Safety] Emergency stop pressed (input X{channel}) - " +
                (testing ? "stopping the running test" : "no test is running") +
                "; cutting all outputs.");

            CancelActiveTestForEmergencyStop();
            RepublishEmergencyStopState();
            RaiseEmergencyStopChanged(true);

            bool safe = await CutAllOutputsForEmergencyStopAsync().ConfigureAwait(false);
            if (!safe)
            {
                Publish(CurrentSnapshot with
                {
                    Phase = TestPhase.Unsafe,
                    OutputsSafe = false,
                    StepMessage = L("ErrOutputsUnsafe",
                        "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
                });
            }
        }
        else
        {
            LogMessage?.Invoke($"[Safety] Emergency stop released (input X{channel}) - start is allowed again.");
            RepublishEmergencyStopState();
            if (CurrentSnapshot.StartBlockReasonCode == StartBlockCodes.EmergencyStop)
            {
                Publish(CurrentSnapshot with
                {
                    StartBlockReason = string.Empty,
                    StartBlockReasonCode = string.Empty
                });
            }
            RaiseEmergencyStopChanged(false);
        }
    }

    private void CancelActiveTestForEmergencyStop()
    {
        CancellationTokenSource? cts;
        lock (_activeTestGate)
            cts = _activeTestCts;
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 测试恰好刚结束并释放了令牌源，无需取消。
        }
    }

    /// <summary>
    /// 急停时的直接输出切断：不等待测试序列收尾（例如序列正卡在人工输入的模态窗口上），
    /// 立即关闭程控电源与 IO 全部通道，并撤销 PLC 放行信号。
    /// </summary>
    private async Task<bool> CutAllOutputsForEmergencyStopAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(OutputShutdownTimeout);
            bool supplyOff = await _supply.TurnOffAsync(timeout.Token).ConfigureAwait(false);
            bool ioOff = await _io.SetAllOffAsync(timeout.Token).ConfigureAwait(false);
            await DeassertReleaseAsync(CancellationToken.None).ConfigureAwait(false);
            bool safe = supplyOff && ioOff;
            if (!safe)
                LogMessage?.Invoke("[Safety] Emergency stop could not confirm all outputs OFF; hardware state is unknown.");
            return safe;
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke(
                $"[Safety] Emergency stop output cutoff timed out after {OutputShutdownTimeout.TotalMilliseconds:0} ms; hardware state is unknown.");
            return false;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Safety] Emergency stop output cutoff failed: {ex.Message}");
            return false;
        }
    }

    private void RaiseEmergencyStopChanged(bool active)
    {
        Action<bool>? handlers = EmergencyStopChanged;
        if (handlers == null) return;
        foreach (Action<bool> handler in handlers.GetInvocationList().Cast<Action<bool>>())
        {
            try
            {
                handler(active);
            }
            catch (Exception ex)
            {
                LogMessage?.Invoke($"[Safety] EmergencyStopChanged subscriber failed: {ex.Message}");
            }
        }
    }
}
