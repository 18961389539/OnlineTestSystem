using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的待机产品接入检测自动开测部分（partial 拆分）。
/// <para>
/// 全局开关 <see cref="AppRuntimeSettings.EnableStandbyProductDetection"/> 打开后，主界面待机监控期间：
/// 按配方“有效供电类型”先断开两路供电继电器、启动对应程控电源（HEC-1110 交流 / PSU 直流）输出，
/// 再闭合对应供电继电器并保持。ZWD415 电表持续检测电压 &gt; 1V 且电流 &gt; PowerOffResetCurrentA
/// 连续达到 StartCurrentHoldMs 后，走统一启动入口 <see cref="RequestStart"/> 自动开测。
/// 一台测试结束/NG/中止后保持待机供电，必须先等电流降到阈值以下（产品拔出/停机）完成复位，
/// 再次检测到电流上升才会自动开始下一台。
/// 急停、停止监控、切入维护页或关闭开关时立即断源输出并断开两路继电器；急停复位/返回测试页后自动恢复待机。
/// 手动测试模式不参与待机供电与自动开测。
/// </para>
/// </summary>
public sealed partial class TestEngine
{
    private readonly record struct StandbySupplyKey(
        PowerSupplyType SupplyType,
        SupplyDeviceKind? Device,
        double TestVoltage,
        double RatedFrequencyHz,
        double CurrentLimitA,
        double DcCompensation,
        int DcDecimalPlaces);

    private volatile bool _standbySupplyActive;
    private StandbySupplyKey? _standbyActiveKey;
    private volatile bool _standbyConfigDirty = true;
    private volatile bool _standbyDetectionArmed = true;
    private DateTimeOffset? _standbyDetectQualifiedAt;
    private DateTimeOffset? _standbyClearQualifiedAt;
    private DateTimeOffset _standbyRetryAfterUtc = DateTimeOffset.MinValue;

    private static readonly TimeSpan StandbySwitchTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StandbyRetryDelay = TimeSpan.FromSeconds(3);

    private StandbySupplyKey ComputeStandbyKey(SupplyPlan plan)
        => new(
            plan.SupplyType,
            plan.Device,
            plan.TestVoltage,
            plan.RatedFrequencyHz,
            plan.CurrentLimitA,
            _settings.DcVoltageCompensation,
            _settings.DcVoltageDecimalPlaces);

    /// <summary>当前是否满足“待机应保持供电”的全部条件，并给出最新供电方案。</summary>
    private bool ShouldStandbySupplyBeActive(out SupplyPlan plan)
    {
        plan = _supply.ResolvePlan(_model);
        return _settings.EnableStandbyProductDetection
            && !ManualTestMode
            && !IsEmergencyStopActive
            && !IsTesting
            && _io.IsConnected
            && CurrentSnapshot.Phase != TestPhase.Unsafe
            && CurrentSnapshot.OutputsSafe != false
            && plan.IsAvailable;
    }

    /// <summary>本次测试开始时是否可以沿用待机已经开启的电源输出与闭合继电器（不重启电源）。</summary>
    private bool CanKeepStandbySupplyForTestStart()
    {
        if (!_settings.EnableStandbyProductDetection || ManualTestMode) return false;
        if (!_standbySupplyActive || _standbyConfigDirty || IsEmergencyStopActive) return false;
        var plan = _supply.ResolvePlan(_model);
        return plan.IsAvailable && _standbyActiveKey == ComputeStandbyKey(plan);
    }

    /// <summary>
    /// 标记待机供电已不再处于“已确认开启并闭合”的状态。
    /// 任何主动断电/开继电器/急停/停止监控的路径都必须调用，避免后续误以为待机仍带电。
    /// </summary>
    private void MarkStandbySupplyInactive()
    {
        _standbySupplyActive = false;
        _standbyActiveKey = null;
        _standbyDetectQualifiedAt = null;
        _standbyClearQualifiedAt = null;
    }

    /// <summary>
    /// 监控循环每拍开头调用：让待机供电硬件状态与当前配置/开关/急停状态保持一致。
    /// 开关或配方切换后无需重启监控即可自动生效（先断旧路，再启动新电源，最后合新路）。
    /// </summary>
    private async Task ReconcileStandbySupplyAsync(CancellationToken ct)
    {
        if (IsTesting) return;

        SupplyPlan plan;
        bool shouldActive;
        try
        {
            shouldActive = ShouldStandbySupplyBeActive(out plan);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Standby] Resolve supply plan failed: {ex.Message}");
            return;
        }

        if (!shouldActive)
        {
            _standbyConfigDirty = false;
            if (_standbySupplyActive)
                await DeactivateStandbySupplyAsync(ct).ConfigureAwait(false);
            return;
        }

        StandbySupplyKey key = ComputeStandbyKey(plan);
        if (_standbySupplyActive && !_standbyConfigDirty && _standbyActiveKey == key)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now < _standbyRetryAfterUtc) return;

        if (await ActivateStandbySupplyAsync(plan, key, ct).ConfigureAwait(false))
        {
            _standbyRetryAfterUtc = DateTimeOffset.MinValue;
            return;
        }

        _standbyRetryAfterUtc = DateTimeOffset.UtcNow + StandbyRetryDelay;
    }

    /// <summary>
    /// 进入待机供电：先确认两台程控电源输出关闭 → 断开两路供电继电器 → 按有效供电类型启动源输出 →
    /// 闭合对应一路继电器。失败时尽力回到全断并返回 false。
    /// </summary>
    private async Task<bool> ActivateStandbySupplyAsync(SupplyPlan plan, StandbySupplyKey key, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StandbySwitchTimeout);
        CancellationToken token = timeout.Token;

        string typeLabel = plan.SupplyType == PowerSupplyType.Dc ? "DC supply" : "AC supply";
        try
        {
            // 先停两台程控电源，再断开两路继电器（先断后合；也避免换配方时旧继电器把新源接到旧回路）。
            if (!await _supply.EnsureAllOffAsync(token).ConfigureAwait(false))
            {
                LogMessage?.Invoke("[Standby] Failed to confirm both supplies OFF before standby power-on");
                await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            bool dcOff = await TrySetChannelAsync(_ioMap.DcSupply, false, token).ConfigureAwait(false);
            bool acOff = await TrySetChannelAsync(_ioMap.AcSupply, false, token).ConfigureAwait(false);
            if (!(dcOff && acOff))
            {
                LogMessage?.Invoke("[Standby] Failed to open supply relays before standby power-on");
                await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            // 两路继电器已确认断开：旧待机供电状态到此结束，再启动新电源。
            MarkStandbySupplyInactive();
            _standbyConfigDirty = false;

            SupplyCheckResult start = await _supply.StartAsync(_model, plan, token).ConfigureAwait(false);
            if (!start.Ok)
            {
                LogMessage?.Invoke($"[Standby] {typeLabel} start failed: {start.ErrorKey ?? "unknown"}");
                await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            int targetChannel = plan.SupplyType == PowerSupplyType.Dc ? _ioMap.DcSupply : _ioMap.AcSupply;
            bool closed = await TrySetChannelAsync(targetChannel, true, token).ConfigureAwait(false);
            if (!closed)
            {
                LogMessage?.Invoke($"[Standby] Failed to close {typeLabel} relay Y{targetChannel}");
                await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            _standbySupplyActive = true;
            _standbyActiveKey = key;
            _standbyDetectQualifiedAt = null;
            _standbyClearQualifiedAt = null;
            string relayName = plan.SupplyType == PowerSupplyType.Dc ? "DcSupply" : "AcSupply";
            LogMessage?.Invoke(
                $"[Standby] Supply ready: {plan.DeviceName} {plan.TestVoltage:0.##}V" +
                (plan.SupplyType == PowerSupplyType.Dc ? string.Empty : $" {plan.RatedFrequencyHz:0.##}Hz") +
                $" limit {plan.CurrentLimitA:0.##}A, relay {relayName} Y{targetChannel}=ON");
            RecordTestEvent("Standby", "SupplyOn",
                $"{plan.DeviceName} {plan.TestVoltage:0.##}V {plan.RatedFrequencyHz:0.##}Hz Y{targetChannel}=ON",
                success: true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke("[Standby] Standby power-on timed out");
            await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Standby] Standby power-on failed: {ex.Message}");
            await DeactivateStandbySupplyAsync(CancellationToken.None).ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>关闭程控电源输出、断开两路供电继电器并确认；失败时锁存 Unsafe 状态。</summary>
    private async Task<bool> DeactivateStandbySupplyAsync(CancellationToken ct)
    {
        bool allOff = await TurnOffSupplyAsync(ct).ConfigureAwait(false);
        MarkStandbySupplyInactive();
        _standbyConfigDirty = false;
        if (!allOff)
        {
            LogMessage?.Invoke("[Standby] Failed to cut standby supply; hardware state is unknown.");
            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.Unsafe,
                OutputsSafe = false,
                StepMessage = L("ErrOutputsUnsafe",
                    "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
            });
        }
        return allOff;
    }

    /// <summary>
    /// 测试结束保持待机供电时的设备状态确认：回读 IO 继电器状态与对应程控电源输出状态，
    /// 必须是“配方对应一路闭合、另一路断开、源输出 ON”。确认失败返回 false，调用方退回断电流程。
    /// </summary>
    private async Task<bool> ConfirmStandbySupplyAsync(CancellationToken ct)
    {
        SupplyPlan plan = _supply.ResolvePlan(_model);
        if (!plan.IsAvailable) return false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        CancellationToken token = timeout.Token;
        try
        {
            bool[]? outputs = await _io.ReadOutputsAsync(token).ConfigureAwait(false);
            if (outputs == null) return false;

            bool IsChannelOn(int channel)
                => channel >= 1 && channel <= outputs.Length && outputs[channel - 1];

            bool targetOn;
            bool otherOff;
            bool sourceOn;
            if (plan.SupplyType == PowerSupplyType.Dc)
            {
                targetOn = IsChannelOn(_ioMap.DcSupply);
                otherOff = !IsChannelOn(_ioMap.AcSupply);
                PowerSupplyReading? reading = _powerSupply == null
                    ? null
                    : await _powerSupply.ReadAsync(token).ConfigureAwait(false);
                sourceOn = reading?.IsOutputOn == true;
            }
            else
            {
                targetOn = IsChannelOn(_ioMap.AcSupply);
                otherOff = !IsChannelOn(_ioMap.DcSupply);
                AcPowerReading? reading = _acPowerSource == null
                    ? null
                    : await _acPowerSource.ReadAsync(token).ConfigureAwait(false);
                sourceOn = reading?.IsOutputOn == true;
            }

            if (!(targetOn && otherOff && sourceOn))
            {
                LogMessage?.Invoke(
                    $"[Standby] Standby supply confirmation failed: targetRelay={targetOn}, otherRelayOff={otherOff}, sourceOn={sourceOn}");
                return false;
            }

            _standbySupplyActive = true;
            _standbyActiveKey = ComputeStandbyKey(plan);
            _standbyConfigDirty = false;
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Standby] Standby supply confirmation failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 待机产品接入检测（在监控循环读到新鲜电表数据后调用）：
    /// 未布防时等待电流低于阈值并持续 StartCurrentHoldMs 完成复位（产品拔出/停机）后才布防；
    /// 布防后需 ZWD415 电压 &gt; 1V 且电流 &gt; PowerOffResetCurrentA 连续 StartCurrentHoldMs，
    /// 条码模式下还要求已确认合格 SN，随后走统一启动入口自动开测。
    /// </summary>
    private void EvaluateStandbyProductDetection(in ElectricReading liveElec, DateTimeOffset now)
    {
        if (!_standbySupplyActive || _standbyConfigDirty) return;
        if (ManualTestMode || IsEmergencyStopActive || IsTesting) return;
        if (_waitingPowerOffAfterTest || CurrentSnapshot.Phase != TestPhase.WaitingStart) return;

        double thresholdA = _model.PowerOffResetCurrentA;
        if (!double.IsFinite(thresholdA) || thresholdA <= 0) return;
        int holdMs = Math.Max(0, _model.StartCurrentHoldMs);
        TimeSpan hold = TimeSpan.FromMilliseconds(holdMs);
        bool isLow = liveElec.Current <= thresholdA;

        if (!_standbyDetectionArmed)
        {
            if (!isLow)
            {
                _standbyClearQualifiedAt = null;
                return;
            }

            _standbyClearQualifiedAt ??= now;
            if (now - _standbyClearQualifiedAt.Value < hold) return;

            _standbyDetectionArmed = true;
            _standbyClearQualifiedAt = null;
            _standbyDetectQualifiedAt = null;
            LogMessage?.Invoke("[Standby] Product removed/power-off cleared; armed for next insertion");
            RecordTestEvent("Standby", "Armed", "Standby detection armed after product removal", success: true);
            return;
        }

        // 条码模式下必须先在界面确认合格 SN（扫描/录入）才允许接入触发；测完清条码后需重新扫码。
        if (IsUseBarcodeEnabled())
        {
            bool confirmed = IsBarcodeConfirmed?.Invoke() == true;
            bool valid = BarcodeValidation.IsValid(_model, GetCurrentBarcode()?.Trim() ?? string.Empty);
            if (!confirmed || !valid)
            {
                _standbyDetectQualifiedAt = null;
                return;
            }
        }

        bool inserted = liveElec.Voltage > 1.0 && liveElec.Current > thresholdA;
        if (!inserted)
        {
            _standbyDetectQualifiedAt = null;
            return;
        }

        _standbyDetectQualifiedAt ??= now;
        if (now - _standbyDetectQualifiedAt.Value < hold) return;

        _standbyDetectQualifiedAt = null;
        _standbyClearQualifiedAt = null;
        // 触发一次后先解除布防：无论启动成功、被守卫拒绝还是测试结束，都要等拔出复位后再布防，
        // 避免同一台产品被反复自动开测或被守卫拒绝时每拍刷屏。
        _standbyDetectionArmed = false;
        LogMessage?.Invoke(
            $"[Standby] Product detected: V={liveElec.Voltage:0.##}V I={liveElec.Current:0.###}A (threshold {thresholdA:0.###}A) - requesting start");
        RecordTestEvent("Standby", "ProductDetected",
            $"V={liveElec.Voltage:0.##}V I={liveElec.Current:0.###}A", success: true);
        RequestStart();
    }
}
