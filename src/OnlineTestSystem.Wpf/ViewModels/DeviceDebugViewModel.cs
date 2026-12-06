using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 输出通道状态。IIOController 只能写、不能读回，因此这里记录的是"最后一次已确认的写入"，
/// 重连后必须回到 Unknown，不能假定硬件仍保持上次状态。
/// </summary>
public enum DebugChannelState
{
    Unknown,
    On,
    Off
}

public partial class DeviceDebugViewModel : ObservableObject
{
    private readonly HardwareManager _hw;

    [ObservableProperty] private bool _isKpaUnit = true;
    [ObservableProperty] private bool _isInH2OUnit;
    [ObservableProperty] private string _pressureValue = string.Empty;
    [ObservableProperty] private string _pressureUnitLabel = "kPa";
    [ObservableProperty] private bool _isPressureConnected;
    [ObservableProperty] private string _pressureConnectionText = string.Empty;
    [ObservableProperty] private string _pressureLastReadText = string.Empty;

    [ObservableProperty] private string _temperature = string.Empty;
    [ObservableProperty] private string _humidity = string.Empty;
    [ObservableProperty] private string _atmosphericPressure = string.Empty;
    [ObservableProperty] private bool _isEnvironmentConnected;
    [ObservableProperty] private string _environmentConnectionText = string.Empty;
    [ObservableProperty] private string _environmentLastReadText = string.Empty;

    [ObservableProperty] private string _voltage = string.Empty;
    [ObservableProperty] private string _current = string.Empty;
    [ObservableProperty] private string _power = string.Empty;
    [ObservableProperty] private string _frequency = string.Empty;
    [ObservableProperty] private bool _isElectricConnected;
    [ObservableProperty] private string _electricConnectionText = string.Empty;
    [ObservableProperty] private string _electricLastReadText = string.Empty;

    [ObservableProperty] private string _ioStatus = "Disconnected";
    [ObservableProperty] private bool _isIoConnected;
    [ObservableProperty] private int _selectedChannel = 1;
    [ObservableProperty] private string _debugNotice = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel1On))]
    private DebugChannelState _channel1State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel2On))]
    private DebugChannelState _channel2State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel3On))]
    private DebugChannelState _channel3State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel4On))]
    private DebugChannelState _channel4State = DebugChannelState.Unknown;

    public bool IsChannel1On => Channel1State == DebugChannelState.On;
    public bool IsChannel2On => Channel2State == DebugChannelState.On;
    public bool IsChannel3On => Channel3State == DebugChannelState.On;
    public bool IsChannel4On => Channel4State == DebugChannelState.On;

    /// <summary>执行通道动作前的确认钩子；由视图层弹出确认框。未注入时不阻断。</summary>
    public Func<int, bool, Task<bool>>? ConfirmChannelChangeHandler { get; set; }

    public DeviceDebugViewModel(HardwareManager hw, OnlineTestRepository repo)
    {
        _hw = hw;
        _repo = repo;
        var neverRead = Loc.T("MsgDebugNeverRead", "Not read yet");
        PressureLastReadText = neverRead;
        EnvironmentLastReadText = neverRead;
        ElectricLastReadText = neverRead;
        RefreshStatus();
    }

    private readonly OnlineTestRepository _repo;

    public async Task InitializeAsync()
    {
        var settings = await _repo.GetRuntimeSettingsAsync();
        var model = await _repo.GetActiveModelAsync();
        var errors = await _hw.ApplySettingsAsync(settings, model.RotateVol, connectTempHumiEvenIfDisabled: true);
        RefreshStatus();
        ResetChannelStates();
        DebugNotice = errors.Count == 0
            ? Loc.T(_hw.UseMock ? "MsgDebugMockReady" : "MsgDebugAllReady", _hw.UseMock ? "Mock debug devices connected." : "All debug serial devices connected.")
            : Loc.F("MsgDebugOfflineSummary", "{0} device(s) not connected. Check the port settings on System & Ports, then press Link Card / Read again.",
                errors.Count);
    }

    public async Task CleanupAsync()
    {
        ResetChannelStates();
        await _hw.DisconnectAllAsync();
        RefreshStatus();
    }

    public void RefreshStatus()
    {
        IsIoConnected = _hw.IO.IsConnected;
        IoStatus = Loc.T(_hw.IO.IsConnected ? (_hw.UseMock ? "IoMockConnected" : "IoConnected") : "IoDisconnected", _hw.IO.IsConnected ? (_hw.UseMock ? "Mock Connected" : "Connected") : "Disconnected");
        RefreshDeviceConnectionStatuses();
    }

    private void RefreshDeviceConnectionStatuses()
    {
        IsPressureConnected = _hw.Pressure.IsConnected;
        PressureConnectionText = Loc.T(IsPressureConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsPressureConnected ? "Connected" : "Disconnected");

        IsEnvironmentConnected = _hw.TempHumi.IsConnected;
        EnvironmentConnectionText = Loc.T(IsEnvironmentConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsEnvironmentConnected ? "Connected" : "Disconnected");

        IsElectricConnected = _hw.Electric.IsConnected;
        ElectricConnectionText = Loc.T(IsElectricConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsElectricConnected ? "Connected" : "Disconnected");
    }

    private static string FormatLastReadText()
        => Loc.F("MsgDebugLastRead", "Last successful read: {0}", DateTime.Now.ToString("HH:mm:ss"));

    private void ResetChannelStates()
    {
        Channel1State = DebugChannelState.Unknown;
        Channel2State = DebugChannelState.Unknown;
        Channel3State = DebugChannelState.Unknown;
        Channel4State = DebugChannelState.Unknown;
    }

    private void SetChannelState(int channel, bool on)
    {
        var state = on ? DebugChannelState.On : DebugChannelState.Off;
        switch (channel)
        {
            case 1: Channel1State = state; break;
            case 2: Channel2State = state; break;
            case 3: Channel3State = state; break;
            case 4: Channel4State = state; break;
        }
    }

    private async Task<bool> ConfirmChannelChangeAsync(int channel, bool on)
        => ConfirmChannelChangeHandler == null || await ConfirmChannelChangeHandler(channel, on);

    [RelayCommand]
    private async Task LinkCardAsync()
    {
        try
        {
            if (!_hw.IO.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.IO.ConnectAsync(settings.Com4I4D);
            }
            IsIoConnected = _hw.IO.IsConnected;
            IoStatus = Loc.T(_hw.IO.IsConnected ? (_hw.UseMock ? "IoMockLinkOk" : "IoLinkOk") : "IoConnectFailed", _hw.IO.IsConnected ? (_hw.UseMock ? "Mock Link OK" : "Link OK") : "Connect Failed");
            // 重新链接后硬件实际输出未知，清除本地镜像，避免显示过期状态误导操作。
            if (_hw.IO.IsConnected) ResetChannelStates();
            DebugNotice = Loc.T(_hw.IO.IsConnected ? "MsgCardReady" : "MsgCardFailed", _hw.IO.IsConnected ? "4I4D card ready." : "4I4D connection failed.");
        }
        catch (Exception ex)
        {
            IoStatus = Loc.T("IoConnectFailed", "Connect Failed");
            IsIoConnected = false;
            DebugNotice = Loc.F("MsgCardError", "4I4D connect error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private async Task SwitchUnitAsync()
    {
        try
        {
            if (!_hw.Pressure.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Pressure.ConnectAsync(settings.Com218A);
            }
            var unit = IsKpaUnit ? PressureUnit.KPa : PressureUnit.InH2O;
            bool ok = await _hw.Pressure.SwitchUnitAsync(unit);
            PressureUnitLabel = IsKpaUnit ? "kPa" : "In.H2O";
            DebugNotice = ok ? Loc.F("MsgUnitSwitched", "218A unit switched to {0}.", PressureUnitLabel) : Loc.T("MsgUnitSwitchFailed", "218A unit switch failed.");
        }
        catch (Exception ex)
        {
            DebugNotice = Loc.F("MsgUnitSwitchError", "218A switch unit error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private async Task ReadPressureAsync()
    {
        try
        {
            if (!_hw.Pressure.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Pressure.ConnectAsync(settings.Com218A);
            }
            var val = await _hw.Pressure.ReadPressureAsync();
            PressureValue = val.HasValue ? val.Value.ToString("0.000") : "ERR";
            if (val.HasValue) PressureLastReadText = FormatLastReadText();
            DebugNotice = Loc.T(val.HasValue ? "Msg218AReadOk" : "Msg218AReadFail", val.HasValue ? "218A read OK." : "218A read failed or timed out.");
        }
        catch (Exception ex)
        {
            PressureValue = "ERR";
            DebugNotice = Loc.F("Msg218AReadError", "218A read error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private async Task ReadTempHumiAsync()
    {
        try
        {
            if (!_hw.TempHumi.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.TempHumi.ConnectAsync(settings.ComDwsp);
            }
            var val = await _hw.TempHumi.ReadAsync();
            if (val.HasValue)
            {
                Temperature = val.Value.Temperature.ToString("0.0");
                Humidity = val.Value.Humidity.ToString("0.0");
                AtmosphericPressure = val.Value.AtmosphericPressure.ToString("0.00");
                EnvironmentLastReadText = FormatLastReadText();
                DebugNotice = Loc.T("MsgBdsReadOk", "BDSWL read OK.");
            }
            else
            {
                DebugNotice = Loc.T("MsgBdsReadFail", "BDSWL read failed or timed out.");
            }
        }
        catch (Exception ex)
        {
            DebugNotice = Loc.F("MsgBdsReadError", "BDSWL read error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private async Task ReadElectricAsync()
    {
        try
        {
            if (!_hw.Electric.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Electric.ConnectAsync(settings.Com871XC);
            }
            var val = await _hw.Electric.ReadAsync();
            if (val.HasValue)
            {
                Voltage = val.Value.Voltage.ToString("0.00");
                Current = val.Value.Current.ToString("0.00");
                Power = val.Value.Power.ToString("0.00");
                Frequency = val.Value.Frequency.ToString("0");
                ElectricLastReadText = FormatLastReadText();
                DebugNotice = Loc.T("MsgMeterReadOk", "871XC/ZWD415 read OK.");
            }
            else
            {
                DebugNotice = Loc.T("MsgMeterReadFail", "871XC/ZWD415 read failed or timed out.");
            }
        }
        catch (Exception ex)
        {
            DebugNotice = Loc.F("MsgMeterReadError", "871XC/ZWD415 read error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private async Task ToggleChannelAsync(string channelStr)
    {
        if (!int.TryParse(channelStr, out int ch)) return;
        bool currentlyOn = ch switch
        {
            1 => IsChannel1On,
            2 => IsChannel2On,
            3 => IsChannel3On,
            4 => IsChannel4On,
            _ => false
        };
        await SetChannelAsync(channelStr, !currentlyOn);
    }

    [RelayCommand]
    private async Task SetChannelOnAsync(string channelStr)
        => await SetChannelAsync(channelStr, true);

    [RelayCommand]
    private async Task SetChannelOffAsync(string channelStr)
        => await SetChannelAsync(channelStr, false);

    private async Task SetChannelAsync(string channelStr, bool on)
    {
        if (!int.TryParse(channelStr, out int ch)) return;
        if (!_hw.IO.IsConnected)
        {
            RefreshStatus();
            DebugNotice = Loc.T("MsgLinkCardFirst", "Please link 4I4D card first.");
            return;
        }
        if (!await ConfirmChannelChangeAsync(ch, on)) return;

        bool ok = await _hw.IO.SetChannelAsync(ch, on);
        RefreshStatus();
        if (ok)
        {
            SetChannelState(ch, on);
            DebugNotice = Loc.F("MsgChannelSet", "Channel {0} {1}.", ch, on ? "ON" : "OFF");
        }
        else
        {
            // 写入失败时硬件状态不可知，宁可显示 ? 也不显示可能错误的旧状态。
            ResetChannelStates();
            DebugNotice = Loc.F("MsgChannelSetFail", "Channel {0} {1} failed.", ch, on ? "ON" : "OFF");
        }
    }
}
