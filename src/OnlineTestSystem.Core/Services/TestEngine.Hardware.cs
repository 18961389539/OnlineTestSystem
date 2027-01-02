using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Hardware 部分（partial 拆分，主文件为 TestEngine.cs）。
/// </summary>
public sealed partial class TestEngine
{
    /// <summary>最近一次开测初始化是否沿用了已就绪的待机供电（决定是否还需要等新上电稳定时间）。</summary>
    private bool _lastInitKeptStandbySupply;

    private async Task<bool> TrySetChannelAsync(int channel, bool on, CancellationToken ct)
    {
        bool ok;
        try
        {
            ok = await _io.SetChannelAsync(channel, on, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} threw an exception: {ex.Message}");
            RecordTestEvent("DeviceAction", "IOChannel", $"Y{channel}={(on ? "ON" : "OFF")}: {ex.Message}", success: false);
            return false;
        }

        if (!ok)
            LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} failed (no response or mismatched response)");

        RecordTestEvent("DeviceAction", "IOChannel", $"Y{channel}={(on ? "ON" : "OFF")}", success: ok);
        return ok;
    }

    /// <summary>
    /// 批量下发一组输出变化（批量能力由 IO 驱动提供，默认逐路写保持兼容）。
    /// 任一通道失败整批返回 false：调用方按失败中止测试并走安全复位，不再基于错误气路继续。
    /// </summary>
    private async Task<bool> TrySetChannelsAsync(IReadOnlyList<(int Channel, bool On)> changes, CancellationToken ct)
    {
        if (changes.Count == 0) return true;
        bool ok;
        try
        {
            ok = await _io.SetChannelsAsync(changes, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            foreach (var (channel, on) in changes)
            {
                LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} threw an exception: {ex.Message}");
                RecordTestEvent("DeviceAction", "IOChannel", $"Y{channel}={(on ? "ON" : "OFF")}: {ex.Message}", success: false);
            }
            return false;
        }

        if (!ok)
        {
            foreach (var (channel, on) in changes)
                LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} failed (no response or mismatched response)");
        }
        foreach (var (channel, on) in changes)
            RecordTestEvent("DeviceAction", "IOChannel", $"Y{channel}={(on ? "ON" : "OFF")}", success: ok);
        return ok;
    }

    /// <summary>
    /// 复位气缸与三色灯到安全姿态：黄/绿/红灯全灭、供电继电器全断、四路堵孔气缸全部缩回（所有孔通大气）。
    /// 通道号按 <see cref="IoChannelMapping"/> 取（默认 Y3 全开、Y4 效率1、Y9 效率2、Y10 效率3、Y5 黄灯、Y6 绿灯、Y7 红灯）。
    /// 四路气缸全部成功才返回 true；任一路失败说明气路状态不可信，测试不得开始 / 输出不安全。
    /// <para>
    /// 注意：安全姿态不能套用任何一个测试步骤的气缸组合。以前这里沿用旧版 initCylinder 的
    /// Eta1 姿态（Y3 堵、Y4 通、Y9/Y10 堵），与「效率1」步骤的组合完全相同，
    /// 导致 NG 停机等待确认或采样中止时，气缸在测试尚未收尾时就提前摆成了下一步（效率1）的姿态，
    /// 现场看起来像测试没完成就执行了下一步动作。现在改为与启动零点校准一致的四缸全缩回：
    /// 所有孔同时通气泄压，不指向任何测试步骤；真正的步骤气路由各步骤开始时自行下发。
    /// </para>
    /// </summary>
    private async Task<bool> ResetCylindersAndLightsAsync(CancellationToken ct, bool includeSupplyRelays = true)
    {
        _redLightCts?.Cancel();
        await DeassertReleaseAsync(CancellationToken.None);
        // 三色灯、供电继电器与四路气缸一次性批量下发：真机驱动用 FC0F 多线圈合并为一个帧（先读回现状避免误动未列出的通道）；
        // 兼容实现/测试替身逐路执行，语义与原来逐路 TrySetChannelAsync 完全一致（全部都要尝试，不短路）。
        var changes = new List<(int Channel, bool On)>(9)
        {
            (_ioMap.YellowLight, false),
            (_ioMap.RedLight, false),
            (_ioMap.GreenLight, false)
        };
        if (includeSupplyRelays)
        {
            // 任何上电前先确认两路供电继电器断开（上电时按供电类型再合对应一路，先断后合）。
            changes.Add((_ioMap.AcSupply, false));
            changes.Add((_ioMap.DcSupply, false));
        }
        changes.Add((_ioMap.OpenCylinder, false));
        changes.Add((_ioMap.EtaCylinder, false));
        changes.Add((_ioMap.EtaCylinder2, false));
        changes.Add((_ioMap.EtaCylinder3, false));

        bool ok = await TrySetChannelsAsync(changes, ct);
        if (includeSupplyRelays)
            MarkStandbySupplyInactive();
        return ok;
    }

    /// <summary>
    /// 开测初始化：气缸与三色灯复位后点亮黄灯表示自动测试进行中，再按配方供电类型启动对应程控电源。
    /// 启用待机检测且待机供电已经就绪时沿用当前输出与闭合继电器，不切断再重启电源。
    /// </summary>
    private async Task<bool> InitCylindersAsync(CancellationToken ct, bool keepStandbySupply = false)
    {
        bool keepStandby = keepStandbySupply && CanKeepStandbySupplyForTestStart();
        _lastInitKeptStandbySupply = keepStandby;
        if (!await ResetCylindersAndLightsAsync(ct, includeSupplyRelays: !keepStandby)) return false;
        // 自动测试过程中黄灯常亮；测试收尾由放行评估切换为绿灯/红灯/黄灯保持，中止或急停由复位流程全灭。
        await TrySetChannelAsync(_ioMap.YellowLight, true, ct).ConfigureAwait(false);
        if (ManualTestMode)
        {
            // 旧版手动测试模式：不自动上电（不启动程控电源，也不闭合交流/直流供电继电器）。
            _supplyPlan = _supply.ResolvePlan(_model);
            LogMessage?.Invoke("[Supply] Manual test mode: automatic power-on skipped");
            RecordTestEvent("Supply", "Start", "Manual test mode: automatic power-on skipped", success: true);
            return true;
        }
        if (keepStandby)
        {
            _supplyPlan = _supply.ResolvePlan(_model);
            LogMessage?.Invoke("[Supply] Standby supply kept on for test start");
            RecordTestEvent("Supply", "Start",
                $"{_supply.DeviceName} {_supply.SetVoltage:0.##}V {_supply.SetFrequencyHz:0.##}Hz (standby kept)",
                success: true);
            return true;
        }
        if (!await SelectRecipeSupplyAsync(ct)) return false;
        return true;
    }

    /// <summary>
    /// 按当前配方启动供电：交流走 HEC-1110（PA63000 协议）变频电源、直流走数控直流电源。
    /// 失败记日志，由调用方中止测试。
    /// </summary>
    private async Task<bool> SelectRecipeSupplyAsync(CancellationToken ct)
    {
        try
        {
            // 上电前再解析一次方案：串口状态可能已变化，引擎必须按当下的方案上电。
            _supplyPlan = _supply.ResolvePlan(_model);
            var result = await _supply.StartAsync(_model, _supplyPlan, ct);
            if (!result.Ok)
            {
                string typeLabel = _supplyPlan.SupplyType == PowerSupplyType.Dc ? "DC supply" : "AC supply";
                LogMessage?.Invoke($"[Supply] {typeLabel} start failed: {result.ErrorKey ?? "unknown"}");
                RecordTestEvent("Supply", "Start", $"{typeLabel} start failed: {result.ErrorKey ?? "unknown"}", success: false);
                _lastSampleFailure = SupplyFailureMessage(result.ErrorKey);
                return false;
            }

            // 上电顺序：
            //   交流：HEC-1110 先输出，再合交流供电继电器（先断直流继电器）——柜内交流输出经该继电器到产品；
            //   直流：PSU 先输出，再合直流继电器（先关交流继电器）。
            if (_supplyPlan.SupplyType == PowerSupplyType.Ac)
            {
                bool dcClosed = await TrySetChannelAsync(_ioMap.DcSupply, false, ct);
                bool acClosed = await TrySetChannelAsync(_ioMap.AcSupply, true, ct);
                if (!(dcClosed && acClosed))
                {
                    _lastSampleFailure = L("ErrSupplyRelaySwitch", "Supply relay switch failed - Test Fail");
                    LogMessage?.Invoke("[Supply] AC relay switch failed");
                    return false;
                }
            }
            else
            {
                bool acClosed = await TrySetChannelAsync(_ioMap.AcSupply, false, ct);
                bool dcClosed = await TrySetChannelAsync(_ioMap.DcSupply, true, ct);
                if (!(acClosed && dcClosed))
                {
                    _lastSampleFailure = L("ErrSupplyRelaySwitch", "Supply relay switch failed - Test Fail");
                    LogMessage?.Invoke("[Supply] DC relay switch failed");
                    return false;
                }
            }

            RecordTestEvent("Supply", "Start",
                $"{_supply.DeviceName} {_supply.SetVoltage:0.##}V {_supply.SetFrequencyHz:0.##}Hz", success: true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Supply] Supply switch threw an exception: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 旧版上电后电压检查（对应旧程序 YK_PowerOnOffCleaner + SmartStart）：
    /// <list type="number">
    /// <item>等待 2 秒后读电表；</item>
    /// <item>实测电压 &lt; 1V：弹窗提示检查交直流档位，可重试一次，仍失败则中止；</item>
    /// <item>|实测 − 全局试验电压| ≥ VolDiffer（默认 5V）：弹窗确认是否继续，选否中止；</item>
    /// <item>不做全程容差判定，也不因电压偏差直接判 NG。</item>
    /// </list>
    /// </summary>
    private async Task<bool> VerifyPowerOnVoltageAsync(CancellationToken ct)
    {
        // 手动测试模式：电参数来自本轮开测前的人工输入，不等待/读取电表；
        // 仍按旧版 SmartStart 口径检查输入电压与全局试验电压的偏差（≥ VolDiffer 弹窗确认）。
        if (ManualTestMode)
        {
            if (!_manualElectricReading.HasValue)
            {
                if (!await AcquireManualElectricReadingAsync(ct))
                {
                    return false;
                }
            }
            if (!_manualElectricReading.HasValue)
            {
                _lastSampleFailure = L("ErrManualElectricInputCancelled",
                    "Manual electric parameter input cancelled - Test Aborted");
                return false;
            }

            double manualVoltage = _manualElectricReading.Value.Voltage;
            _supply.RecordMeterVoltage(manualVoltage);
            RecordTestEvent("Supply", "PowerOnVoltage",
                $"Manual input voltage {manualVoltage:0.##} V", success: true);
            return await ConfirmVoltageMismatchIfNeededAsync(manualVoltage);
        }

        if (!_settings.UseMockHardware)
        {
            // 待机供电一直保持且开测前已回读确认源输出 ON/继电器闭合：无需再等上电稳定；
            // 刚从断电状态重新上电（含 NG 恢复继续步骤）才需要等待程控电源/产品建立。
            if (_lastInitKeptStandbySupply)
            {
                if (PowerOnSettleDelay > TimeSpan.Zero)
                    LogMessage?.Invoke("[Supply] Power-on settle delay skipped: standby supply already stable");
            }
            else if (PowerOnSettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(PowerOnSettleDelay, ct);
            }
        }

        ElectricReading? reading;
        try
        {
            reading = await _electric.ReadAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Supply] Power-on voltage read failed: {ex.Message}");
            reading = null;
        }

        if (!reading.HasValue)
        {
            _lastSampleFailure = L("ErrElectricRead", "Electric Read Error - Test Fail");
            return false;
        }

        double voltage = reading.Value.Voltage;
        if (voltage < 1.0)
        {
            RecordTestEvent("Supply", "PowerOnVoltage",
                $"Meter voltage {voltage:0.##} V < 1 V (power-on check failed)", success: false);
            bool retry = ConfirmPowerOnRetryAsync != null && await ConfirmPowerOnRetryAsync();
            if (!retry)
            {
                _lastSampleFailure = L("ErrPowerOnNoVoltage",
                    "Power-on failed: no voltage detected. Check the AC/DC selection and wiring, then retest.");
                return false;
            }

            try
            {
                reading = await _electric.ReadAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                reading = null;
            }

            if (!reading.HasValue || reading.Value.Voltage < 1.0)
            {
                _lastSampleFailure = L("ErrPowerOnNoVoltageRetry",
                    "Power-on failed. Test stopped. Check the power supply and retest.");
                return false;
            }
            voltage = reading.Value.Voltage;
        }

        _supply.RecordMeterVoltage(voltage);
        return await ConfirmVoltageMismatchIfNeededAsync(voltage);
    }

    /// <summary>
    /// 启动电压偏差确认（旧版 VolDiffer 口径）：实测/输入电压与全局试验电压相差达到阈值时询问操作员。
    /// </summary>
    private async Task<bool> ConfirmVoltageMismatchIfNeededAsync(double voltage)
    {
        double diff = Math.Abs(voltage - _testVoltage);
        if (diff >= _settings.VoltageDifferenceLimitV)
        {
            LogMessage?.Invoke(
                $"[Supply] Voltage mismatch: measured {voltage:0.##} V, set {_testVoltage:0.##} V, diff {diff:0.##} V (limit {_settings.VoltageDifferenceLimitV:0.##} V)");
            RecordTestEvent("Supply", "VoltageMismatch",
                $"Measured {voltage:0.##} V, set {_testVoltage:0.##} V, diff {diff:0.##} V", success: true);

            bool continueTest = ConfirmVoltageMismatchAsync != null
                ? await ConfirmVoltageMismatchAsync(diff)
                : true;
            if (!continueTest)
            {
                _lastSampleFailure = L("ErrVoltageMismatchAborted",
                    "Actual voltage differs from set voltage - Test Aborted");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 手动测试模式：每轮测试开始前请求一次人工电参数输入（旧版 frmElecInput）。
    /// 输入成功后本轮全部步骤/孔位沿用该值，不读取电参数仪；取消或非法输入则中止测试。
    /// </summary>
    private async Task<bool> AcquireManualElectricReadingAsync(CancellationToken ct)
    {
        _manualElectricReading = null;

        var handler = RequestManualElectricInputAsync;
        if (handler == null)
        {
            _lastSampleFailure = L("ErrManualElectricInputCancelled",
                "Manual electric parameter input cancelled - Test Aborted");
            return false;
        }

        ManualElectricInput? input;
        try
        {
            input = await handler();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[ManualInput] Electric parameter input failed: {ex.Message}");
            _lastSampleFailure = L("ErrManualElectricInputCancelled",
                "Manual electric parameter input cancelled - Test Aborted");
            return false;
        }

        if (!input.HasValue)
        {
            _lastSampleFailure = L("ErrManualElectricInputCancelled",
                "Manual electric parameter input cancelled - Test Aborted");
            return false;
        }

        var value = input.Value;
        if (!double.IsFinite(value.Voltage) || value.Voltage <= 0
            || !double.IsFinite(value.Current) || value.Current < 0
            || !double.IsFinite(value.PowerFactor) || value.PowerFactor < 0)
        {
            _lastSampleFailure = L("ErrManualElectricInputInvalid",
                "Invalid manual electric parameters - Test Aborted");
            return false;
        }

        var reading = value.ToReading();
        _manualElectricReading = reading;
        _supply.RecordMeterVoltage(reading.Voltage);
        LogMessage?.Invoke(
            $"[ManualInput] V={reading.Voltage:0.###} A={reading.Current:0.###} PF={value.PowerFactor:0.###} P={reading.Power:0.###} W");
        RecordTestEvent("ManualInput", "ElectricParameters",
            $"V={reading.Voltage:0.###}V I={reading.Current:0.###}A PF={value.PowerFactor:0.###} P={reading.Power:0.###}W",
            success: true);

        // 手动输入值立即反映到界面实时区（旧版 ReadDatas 也是在输入后更新显示）。
        Publish(CurrentSnapshot with
        {
            LiveElectric = reading,
            LiveElectricUpdatedAt = DateTimeOffset.Now,
            IsLiveElectricAvailable = true
        });
        PublishLive(reading, DateTimeOffset.Now, true, CurrentSnapshot.ElapsedSeconds);
        return true;
    }

    private string SupplyFailureMessage(string? errorKey) => errorKey switch
    {
        "ErrSupplyRelaySwitch" => L("ErrSupplyRelaySwitch", "Supply relay switch failed - Test Fail"),
        "ErrSupplyNotReady" => L("ErrSupplyNotReady", "Programmable power supply not ready - Test Fail"),
        "ErrSupplySetpoint" => L("ErrSupplySetpoint", "Power supply setpoint rejected - Test Fail"),
        "ErrSupplyOutputOn" => L("ErrSupplyOutputOn", "Power supply output on failed - Test Fail"),
        "ErrSupplyRead" => L("ErrSupplyRead", "Power supply read failed - Test Fail"),
        "ErrSupplyDropped" => L("ErrSupplyDropped", "Power supply output dropped - Test Fail"),
        "ErrSupplyFault" => L("ErrSupplyFault", "Power supply fault - Test Fail"),
        "ErrSupplyVoltageTolerance" => L("ErrSupplyVoltageTolerance", "Supply voltage out of tolerance - Test Fail"),
        SupplyPlanReasonCodes.AcSourceOffline => L("ErrSupplyAcSourceOffline", "AC power source is not connected - Test Fail"),
        SupplyPlanReasonCodes.DcSupplyOffline => L("ErrSupplyDcSupplyOffline", "DC power supply is not connected - Test Fail"),
        SupplyPlanReasonCodes.InvalidConfiguration => L("ErrSupplyInvalidConfiguration", "Supply settings are invalid - Test Fail"),
        _ => L("ErrSupplySelect", "Supply select failed - Test Fail")
    };

    /// <summary>
    /// 测试结束自动切断供电（程控电源输出）并回读确认。
    /// 返回 false 表示至少一路未确认断开（输出状态未知）：调用方保留测量记录但禁止产品放行。
    /// </summary>
    private async Task<bool> TurnOffSupplyAsync(CancellationToken ct)
    {
        MarkStandbySupplyInactive();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(OutputShutdownTimeout);
            bool off = await _supply.TurnOffAsync(timeout.Token).ConfigureAwait(false);
            // 旧版口径：交流/直流供电继电器独立于程控电源，停机时必须一并断开并确认。
            bool acRelayOff = await TrySetChannelAsync(_ioMap.AcSupply, false, timeout.Token);
            bool dcRelayOff = await TrySetChannelAsync(_ioMap.DcSupply, false, timeout.Token);
            bool allOff = off && acRelayOff && dcRelayOff;
            if (!allOff)
                LogMessage?.Invoke("[Supply] Failed to cut power after test (output or supply relay not confirmed off)");
            RecordTestEvent("Supply", "Stop", allOff ? "Output confirmed off" : "Output not confirmed off", success: allOff);
            return allOff;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke(
                $"[Supply] Cutting power after test timed out after {OutputShutdownTimeout.TotalMilliseconds:0} ms (output state unknown).");
            return false;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Supply] Cutting power after test threw an exception: {ex.Message}");
            return false;
        }
    }

    private async Task AbortTestAsync(string stepMessage, CancellationToken ct)
    {
        _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
        bool outputsSafe = false;
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // 复用可配置的超时，而不是写死 2 秒：现场把 OutputShutdownTimeout 调大过，
            // 中止流程却仍然 2 秒就放弃，气路可能停在激励状态且无人知道。
            linkedCts.CancelAfter(OutputShutdownTimeout);
            // 中止先切断供电（含程控电源输出），再复位气缸与灯（不能反过来重新选通配方供电）。
            // 注意不能用 && 短路：即使供电未确认断开，也必须尽力熄灭绿灯/复位气缸并撤销 PLC 放行。
            bool supplyOff = await _supply.TurnOffAsync(linkedCts.Token);
            bool lampsAndCylindersOk = await ResetCylindersAndLightsAsync(linkedCts.Token);
            outputsSafe = supplyOff && lampsAndCylindersOk;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogMessage?.Invoke($"[IO] Safety reset threw an exception: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke("[IO] Safety reset timed out; hardware state is unknown.");
        }

        Publish(CurrentSnapshot with
        {
            Phase = outputsSafe ? TestPhase.Failed : TestPhase.Unsafe,
            OverallStatus = JudgementStatus.NotTested,
            OutputsSafe = outputsSafe,
            CanContinueAfterNgHold = false,
            StepMessage = outputsSafe
                ? stepMessage
                : L("ErrOutputsUnsafe", "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
        });
    }
}
