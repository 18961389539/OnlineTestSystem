using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 设备调试页：程控电源调试增强（常用预设、设定/实际偏差提示、输出定时自动断电）与仪表快捷诊断（218A 信息/零点）。
/// </summary>
public partial class DeviceDebugViewModel
{
    public IReadOnlyList<DebugAutoOffOption> SupplyAutoOffOptions { get; private set; } = Array.Empty<DebugAutoOffOption>();

    [ObservableProperty] private DebugAutoOffOption? _selectedSupplyAutoOff;
    [ObservableProperty] private string _psuDeviationText = string.Empty;
    [ObservableProperty] private string _acDeviationText = string.Empty;
    public bool HasPsuDeviation => !string.IsNullOrWhiteSpace(PsuDeviationText);
    public bool HasAcDeviation => !string.IsNullOrWhiteSpace(AcDeviationText);
    partial void OnPsuDeviationTextChanged(string value) => OnPropertyChanged(nameof(HasPsuDeviation));
    partial void OnAcDeviationTextChanged(string value) => OnPropertyChanged(nameof(HasAcDeviation));

    private CancellationTokenSource? _supplyAutoOffCts;

    [ObservableProperty] private string _pressureInfoText = string.Empty;
    [ObservableProperty] private string _pressureZeroResultText = string.Empty;
    [ObservableProperty] private bool _isPressureZeroConfirmVisible;
    public bool HasPressureInfo => !string.IsNullOrWhiteSpace(PressureInfoText);
    public bool HasPressureZeroResult => !string.IsNullOrWhiteSpace(PressureZeroResultText);
    partial void OnPressureInfoTextChanged(string value) => OnPropertyChanged(nameof(HasPressureInfo));
    partial void OnPressureZeroResultTextChanged(string value) => OnPropertyChanged(nameof(HasPressureZeroResult));

    private void InitializeSupplyExtras()
    {
        SupplyAutoOffOptions = new[]
        {
            new DebugAutoOffOption(0, Loc.T("DebugAutoOffOff", "Off")),
            new DebugAutoOffOption(1, Loc.F("DebugAutoOffSeconds", "{0} s", 1)),
            new DebugAutoOffOption(5, Loc.F("DebugAutoOffSeconds", "{0} s", 5)),
            new DebugAutoOffOption(10, Loc.F("DebugAutoOffSeconds", "{0} s", 10)),
            new DebugAutoOffOption(30, Loc.F("DebugAutoOffSeconds", "{0} s", 30))
        };
        SelectedSupplyAutoOff = SupplyAutoOffOptions[0];
    }

    partial void OnSelectedSupplyAutoOffChanged(DebugAutoOffOption? value)
    {
        if (PowerSupplyOutputOn || AcPowerSourceOutputOn)
            StartSupplyAutoOffTimer();
    }

    // ── 常用预设 ───────────────────────────────────────────────────────

    [RelayCommand]
    private void ApplySupplyPreset(string? preset)
    {
        switch (preset)
        {
            case "psu12":
                PsuVoltageSetpoint = FormatSetpoint(12);
                break;
            case "psu24":
                PsuVoltageSetpoint = FormatSetpoint(24);
                break;
            case "psu48":
                PsuVoltageSetpoint = FormatSetpoint(48);
                break;
            case "ac220_50":
                AcVoltageSetpoint = FormatSetpoint(220);
                AcFrequencySetpoint = FormatSetpoint(50);
                break;
            case "ac230_50":
                AcVoltageSetpoint = FormatSetpoint(230);
                AcFrequencySetpoint = FormatSetpoint(50);
                break;
            case "ac220_60":
                AcVoltageSetpoint = FormatSetpoint(220);
                AcFrequencySetpoint = FormatSetpoint(60);
                break;
        }
        UpdateSupplyDeviationTexts();
        string message = Loc.F("MsgDebugSupplyPresetApplied", "Preset applied: {0}", preset ?? string.Empty);
        SetNotice(message, DebugNoticeSeverity.Info);
        RecordOperation(message);
    }

    // ── 设定值 vs 实际回读偏差提示 ─────────────────────────────────────

    internal void UpdateSupplyDeviationTexts()
    {
        string psu = string.Empty;
        if (PowerSupplyOutputOn
            && TryParseSetpoint(PsuVoltageSetpoint, out double psuSet)
            && _psuVoltageV is { } psuActual)
        {
            double tolerance = Math.Max(0.5, Math.Abs(psuSet) * 0.02);
            if (Math.Abs(psuActual - psuSet) > tolerance)
                psu = Loc.F("MsgDebugPsuDeviation", "Deviation: set {0:0.0} V / actual {1:0.00} V", psuSet, psuActual);
        }
        PsuDeviationText = psu;

        var acParts = new List<string>();
        if (AcPowerSourceOutputOn)
        {
            if (TryParseSetpoint(AcVoltageSetpoint, out double acVoltSet)
                && _acVoltageV is { } acVoltActual)
            {
                double tolerance = Math.Max(0.5, Math.Abs(acVoltSet) * 0.02);
                if (Math.Abs(acVoltActual - acVoltSet) > tolerance)
                    acParts.Add(Loc.F("MsgDebugAcVoltageDeviation", "set {0:0.0} V / actual {1:0.0} V", acVoltSet, acVoltActual));
            }
            if (TryParseSetpoint(AcFrequencySetpoint, out double acFreqSet)
                && _acFrequencyHz is { } acFreqActual
                && Math.Abs(acFreqActual - acFreqSet) > 0.5)
            {
                acParts.Add(Loc.F("MsgDebugAcFrequencyDeviation", "set {0:0.0} Hz / actual {1:0.0} Hz", acFreqSet, acFreqActual));
            }
        }
        AcDeviationText = acParts.Count == 0
            ? string.Empty
            : Loc.T("MsgDebugAcDeviationPrefix", "Deviation:") + " " + string.Join(" · ", acParts);
    }

    // ── 输出定时自动断电 ───────────────────────────────────────────────

    internal void EnsureSupplyAutoOffTimer()
    {
        if (PowerSupplyOutputOn || AcPowerSourceOutputOn)
        {
            if (_supplyAutoOffCts == null) StartSupplyAutoOffTimer();
        }
        else
        {
            CancelSupplyAutoOffTimer();
        }
    }

    private void StartSupplyAutoOffTimer()
    {
        CancelSupplyAutoOffTimer();
        int seconds = SelectedSupplyAutoOff?.Seconds ?? 0;
        if (seconds <= 0) return;
        var cts = new CancellationTokenSource();
        _supplyAutoOffCts = cts;
        _ = RunSupplyAutoOffTimerAsync(seconds, cts.Token);
    }

    internal void CancelSupplyAutoOffTimer()
    {
        var cts = _supplyAutoOffCts;
        _supplyAutoOffCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    private async Task RunSupplyAutoOffTimerAsync(int seconds, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), ct);
            if (ct.IsCancellationRequested) return;
            await _opGate.WaitAsync(ct);
            try
            {
                bool any = false;
                if (_hw.PowerSupply.IsConnected && PowerSupplyOutputOn)
                {
                    try { await _hw.PowerSupply.SetOutputAsync(false); any = true; } catch { /* 回读会显示真实状态 */ }
                }
                if (_hw.AcPowerSource.IsConnected && AcPowerSourceOutputOn)
                {
                    try { await _hw.AcPowerSource.SetOutputAsync(false); any = true; } catch { /* 回读会显示真实状态 */ }
                }
                await RefreshSupplyReadoutCoreAsync(ct);
                if (any)
                {
                    string message = Loc.F("MsgDebugSupplyAutoOffTriggered",
                        "Programmable supply output turned OFF automatically after {0} s.", seconds);
                    SetNotice(message, DebugNoticeSeverity.Warning);
                    RecordOperation(message);
                }
            }
            finally
            {
                _opGate.Release();
                CancelSupplyAutoOffTimer();
                CaptureSample();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 用户已关闭定时/输出或离开页面：正常取消。
        }
        catch
        {
            // 定时任务异常不影响其它调试操作。
        }
    }

    // ── 单台电源独立读取 ───────────────────────────────────────────────

    private async Task ReadPsuOnlyCoreAsync(bool announce)
    {
        bool? result = await ReadPsuOnceAsync();
        UpdateSupplyDeviationTexts();
        RefreshDeviceConnectionStatuses();
        if (!announce) return;
        if (result == true)
            SetNotice(Loc.T("MsgDebugPsuReadOk", "PSU read OK."), DebugNoticeSeverity.Success);
        else if (result == false)
            SetNotice(Loc.T("MsgDebugPsuReadFail", "PSU read failed or timed out."), DebugNoticeSeverity.Error);
        else
            SetNotice(Loc.T("MsgSupplyNotConnected", "No programmable supply connected."), DebugNoticeSeverity.Warning);
    }

    private async Task ReadAcOnlyCoreAsync(bool announce)
    {
        bool? result = await ReadAcOnceAsync();
        UpdateSupplyDeviationTexts();
        RefreshDeviceConnectionStatuses();
        if (!announce) return;
        if (result == true)
            SetNotice(Loc.T("MsgDebugAcReadOk", "HEC-1110 read OK."), DebugNoticeSeverity.Success);
        else if (result == false)
            SetNotice(Loc.T("MsgDebugAcReadFail", "HEC-1110 read failed or timed out."), DebugNoticeSeverity.Error);
        else
            SetNotice(Loc.T("MsgSupplyNotConnected", "No programmable supply connected."), DebugNoticeSeverity.Warning);
    }

    // ── 仪表快捷诊断：218A 信息 / 零点清零 ─────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadPressureInfoAsync() => RunExclusiveAsync(ReadPressureInfoCoreAsync);

    private async Task ReadPressureInfoCoreAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_hw.Pressure.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Pressure.ConnectAsync(settings.Com218A);
            }
            if (!_hw.Pressure.IsConnected)
            {
                SetNotice(Loc.F("MsgDebugDeviceNotConnected", "{0} is not connected.", "218A"), DebugNoticeSeverity.Warning);
                return;
            }

            var parts = new List<string>();
            string? firmware = null;
            try { firmware = await _hw.Pressure.ReadFirmwareVersionAsync(); } catch { /* 版本读取失败不阻断其它信息 */ }
            if (_hw.Const218ACommunicator is { } communicator)
            {
                try
                {
                    var identity = await communicator.ReadIdentityAsync();
                    if (identity != null)
                    {
                        if (!string.IsNullOrWhiteSpace(identity.Model))
                            parts.Add(Loc.F("MsgDebugPressureInfoModel", "Model {0}", identity.Model));
                        if (!string.IsNullOrWhiteSpace(identity.SerialNumber))
                            parts.Add(Loc.F("MsgDebugPressureInfoSerial", "SN {0}", identity.SerialNumber));
                        if (!string.IsNullOrWhiteSpace(identity.SoftwareVersion))
                            parts.Add(Loc.F("MsgDebugPressureInfoFirmware", "Firmware {0}", identity.SoftwareVersion));
                    }
                }
                catch { /* 仪表不支持 *IDN? 时退回仅显示固件版本 */ }
            }
            if (!string.IsNullOrWhiteSpace(firmware) && !parts.Any(p => p.Contains(firmware!, StringComparison.Ordinal)))
                parts.Add(Loc.F("MsgDebugPressureInfoFirmware", "Firmware {0}", firmware));

            PressureInfoText = parts.Count == 0
                ? Loc.T("MsgDebugPressureInfoEmpty", "No instrument identity information returned.")
                : string.Join(" · ", parts);
            RecordReadSuccess(DeviceKind.Pressure, sw);
            SetNotice(Loc.T("MsgDebugPressureInfoOk", "218A instrument information read."), DebugNoticeSeverity.Success);
            RecordOperation(PressureInfoText);
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.Pressure, ex.Message, sw);
            SetNotice(Loc.F("MsgDebugPressureInfoFailed", "Failed to read 218A information: {0}", ex.Message),
                DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private void ArmPressureZero()
    {
        PressureZeroResultText = string.Empty;
        IsPressureZeroConfirmVisible = true;
    }

    [RelayCommand]
    private void CancelPressureZero()
    {
        IsPressureZeroConfirmVisible = false;
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ConfirmPressureZeroAsync() => RunExclusiveAsync(ConfirmPressureZeroCoreAsync);

    private async Task ConfirmPressureZeroCoreAsync()
    {
        IsPressureZeroConfirmVisible = false;
        PressureZeroResultText = string.Empty;
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_hw.Pressure.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Pressure.ConnectAsync(settings.Com218A);
            }
            if (!_hw.Pressure.IsConnected)
            {
                PressureZeroResultText = Loc.F("MsgDebugDeviceNotConnected", "{0} is not connected.", "218A");
                SetNotice(PressureZeroResultText, DebugNoticeSeverity.Warning);
                return;
            }

            var result = await _hw.Pressure.ZeroModuleAsync();
            if (result.Succeeded)
            {
                PressureZeroResultText = Loc.T("MsgDebugPressureZeroOk", "218A zero calibration completed.");
                RecordReadSuccess(DeviceKind.Pressure, sw);
                SetNotice(PressureZeroResultText, DebugNoticeSeverity.Success);
                RecordOperation(PressureZeroResultText);
                await ReadPressureCoreAsync(announce: false);
            }
            else
            {
                string detail = string.IsNullOrWhiteSpace(result.Message)
                    ? result.Outcome switch
                    {
                        PressureZeroOutcome.NotConnected => Loc.F("MsgDebugDeviceNotConnected", "{0} is not connected.", "218A"),
                        PressureZeroOutcome.Unsupported => Loc.T("MsgDebugPressureZeroUnsupported", "The gauge or firmware does not support zero calibration."),
                        PressureZeroOutcome.DeviceError => Loc.T("MsgDebugPressureZeroDeviceError", "The gauge reported an error during zero calibration."),
                        PressureZeroOutcome.CommunicationError => Loc.T("MsgDebugReadNoResponse", "No response or timeout"),
                        _ => result.Outcome.ToString()
                    }
                    : result.Message;
                PressureZeroResultText = Loc.F("MsgDebugPressureZeroFailed", "218A zero calibration failed: {0}", detail);
                RecordReadFailure(DeviceKind.Pressure, PressureZeroResultText, sw);
                SetNotice(PressureZeroResultText, DebugNoticeSeverity.Error);
                RecordOperation(PressureZeroResultText);
            }
        }
        catch (Exception ex)
        {
            PressureZeroResultText = Loc.F("MsgDebugPressureZeroFailed", "218A zero calibration failed: {0}", ex.Message);
            RecordReadFailure(DeviceKind.Pressure, ex.Message, sw);
            SetNotice(PressureZeroResultText, DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }
}
