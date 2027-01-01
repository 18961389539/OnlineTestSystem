using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 IO 输入监视部分（partial 拆分）：急停 + 启动按钮。
/// 监控运行期间由独立后台循环轮询 IO 卡输入（急停通道见 <see cref="IoChannelMapping.EmergencyStop"/>，
/// 启动按钮通道见 <see cref="IoChannelMapping.LeftStart"/> / <see cref="IoChannelMapping.RightStart"/>）：
/// 急停输入变为 ON：写日志、发布快照/通知宿主、中止正在运行的测试并切断全部输出；
/// 输入复位后解除锁定（不自动续测，需操作员重新启动）。
/// 启动按钮由 <see cref="HandleIoStartInputs"/> 按上升沿触发统一启动入口。
/// </summary>
public sealed partial class TestEngine
{
    private readonly object _activeTestGate = new();
    private CancellationTokenSource? _activeTestCts;
    private CancellationTokenSource? _ioInputCts;
    private Task? _ioInputTask;
    private int _emergencyStopActive;
    private DateTime _lastIoInputReadErrorUtc = DateTime.MinValue;

    /// <summary>急停输入当前是否处于按下（有效）状态。</summary>
    public bool IsEmergencyStopActive => Volatile.Read(ref _emergencyStopActive) != 0;

    /// <summary>
    /// 急停输入状态翻转（true=按下，false=复位）。可能在后台线程触发，宿主负责切回 UI 线程。
    /// </summary>
    public event Action<bool>? EmergencyStopChanged;

    /// <summary>IO 输入轮询周期：沿用安全相关周期（100~250ms），不允许被配置降频得更慢。</summary>
    private int ResolveIoInputPollIntervalMs()
        => Math.Clamp(MonitorPolling.SafetyIntervalMs, 100, 250);

    private void StartIoInputWatcher()
    {
        // 新一次监控从基线开始：启动瞬间已经按住的启动按钮不算一次新按下，避免开机自动开测。
        ResetIoStartInputTracking();
        _ioInputCts = new CancellationTokenSource();
        _ioInputTask = Task.Run(() => IoInputWatchLoopAsync(_ioInputCts.Token));
    }

    private void CancelIoInputWatcher()
    {
        try { _ioInputCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task StopIoInputWatcherAsync()
    {
        if (_ioInputCts == null) return;

        CancelIoInputWatcher();
        if (_ioInputTask != null)
        {
            try
            {
                await _ioInputTask.WaitAsync(MonitorStopTimeout).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (TimeoutException)
            {
                LogMessage?.Invoke("[Safety] IO input watcher stop timed out; input polling may still be finishing.");
            }
            _ioInputTask = null;
        }
        _ioInputCts.Dispose();
        _ioInputCts = null;
    }

    private async Task IoInputWatchLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollIoInputsOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // 读取失败按 30 秒合并日志，避免串口异常时刷屏；读不到输入时保持上一状态，不误触发。
                DateTime now = DateTime.UtcNow;
                if (now - _lastIoInputReadErrorUtc >= TimeSpan.FromSeconds(30))
                {
                    _lastIoInputReadErrorUtc = now;
                    LogMessage?.Invoke($"[Safety] IO input read failed: {ex.Message}");
                }
            }

            try
            {
                await Task.Delay(ResolveIoInputPollIntervalMs(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task PollIoInputsOnceAsync(CancellationToken ct)
    {
        if (!_io.IsConnected)
        {
            // 断开期间按钮状态不可知：重连后的第一帧只建立基线，不把正按住的按钮当成新按下。
            ResetIoStartInputTracking();
            return;
        }

        bool[]? inputs = await _io.ReadInputsAsync(ct).ConfigureAwait(false);
        if (inputs == null || ct.IsCancellationRequested) return;

        // 同一帧的急停与启动按钮共用一份通道映射，避免中途换配置造成两路判定错位。
        IoChannelMapping map = _ioMap;

        int channel = map.EmergencyStop;
        if (channel >= 1 && channel <= inputs.Length)
        {
            // 与设备调试页显示口径一致：输入 ON（true）视为急停按下。
            bool active = inputs[channel - 1];
            await HandleEmergencyStopTransitionAsync(active, channel).ConfigureAwait(false);
        }

        if (ct.IsCancellationRequested) return;
        HandleIoStartInputs(inputs, map);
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

            // 急停期间待机供电必须失效；解除布防，急停复位后恢复待机供电但需拔出/重新插入或人工开测。
            MarkStandbySupplyInactive();
            _standbyDetectionArmed = false;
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
            // 急停复位后按配置自动恢复待机供电（启用待机检测且满足条件时）。
            WakeMonitor();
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
        MarkStandbySupplyInactive();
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
