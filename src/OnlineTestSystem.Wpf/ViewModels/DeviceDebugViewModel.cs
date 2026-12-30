using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 通道状态。写入成功时记录写入结果，也可用「读取 IO 状态」按 FC01/FC02 回读实际输出与输入；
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel5On))]
    private DebugChannelState _channel5State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel6On))]
    private DebugChannelState _channel6State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel7On))]
    private DebugChannelState _channel7State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel8On))]
    private DebugChannelState _channel8State = DebugChannelState.Unknown;

    [ObservableProperty] private DebugChannelState _input1State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input2State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input3State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input4State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input5State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input6State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input7State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input8State = DebugChannelState.Unknown;

    // 通道标签按当前 IO 通道映射生成（Y1..Y8 / X1..X8 + 功能名）
    [ObservableProperty] private string _channel1Label = "Y1";
    [ObservableProperty] private string _channel2Label = "Y2";
    [ObservableProperty] private string _channel3Label = "Y3";
    [ObservableProperty] private string _channel4Label = "Y4";
    [ObservableProperty] private string _channel5Label = "Y5";
    [ObservableProperty] private string _channel6Label = "Y6";
    [ObservableProperty] private string _channel7Label = "Y7";
    [ObservableProperty] private string _channel8Label = "Y8";
    [ObservableProperty] private string _input1Label = "X1";
    [ObservableProperty] private string _input2Label = "X2";
    [ObservableProperty] private string _input3Label = "X3";
    [ObservableProperty] private string _input4Label = "X4";
    [ObservableProperty] private string _input5Label = "X5";
    [ObservableProperty] private string _input6Label = "X6";
    [ObservableProperty] private string _input7Label = "X7";
    [ObservableProperty] private string _input8Label = "X8";

    private IoChannelMapping _ioMap = IoChannelMapping.Default;

    // ── 程控电源调试（v3.5）：设定值 + 单台切换输出 + 读数，带二次确认与互锁 ──
    [ObservableProperty] private bool _isPowerSupplyConnected;
    [ObservableProperty] private bool _isAcPowerSourceConnected;
    [ObservableProperty] private string _powerSupplyConnectionText = string.Empty;
    [ObservableProperty] private string _acPowerSourceConnectionText = string.Empty;
    [ObservableProperty] private string _supplyVoltageSetpoint = "24";
    [ObservableProperty] private string _supplyFrequencySetpoint = "50";
    [ObservableProperty] private string _supplyCurrentLimit = "5";
    [ObservableProperty] private string _powerSupplyReadout = "—";
    [ObservableProperty] private string _acPowerSourceReadout = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSupplyOutputOn))]
    private bool _powerSupplyOutputOn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSupplyOutputOn))]
    private bool _acPowerSourceOutputOn;

    /// <summary>任一台程控电源输出处于开启状态（离开调试页/切主题前需要拦截确认）。</summary>
    public bool IsSupplyOutputOn => PowerSupplyOutputOn || AcPowerSourceOutputOn;

    /// <summary>开启程控电源输出前的确认钩子；由视图层弹确认框，未注入时不阻断。</summary>
    public Func<bool, Task<bool>>? ConfirmSupplyOutputHandler { get; set; }

    public bool IsChannel1On => Channel1State == DebugChannelState.On;
    public bool IsChannel2On => Channel2State == DebugChannelState.On;
    public bool IsChannel3On => Channel3State == DebugChannelState.On;
    public bool IsChannel4On => Channel4State == DebugChannelState.On;
    public bool IsChannel5On => Channel5State == DebugChannelState.On;
    public bool IsChannel6On => Channel6State == DebugChannelState.On;
    public bool IsChannel7On => Channel7State == DebugChannelState.On;
    public bool IsChannel8On => Channel8State == DebugChannelState.On;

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
        ApplyIoMapping(IoChannelMapping.Default);
        RefreshStatus();
    }

    private readonly OnlineTestRepository _repo;

    public async Task InitializeAsync()
    {
        var settings = await _repo.GetRuntimeSettingsAsync();
        ApplyIoMapping(IoChannelMapping.FromJson(settings.IoChannelMapJson));
        var model = await _repo.GetActiveModelAsync();
        var errors = await _hw.ApplySettingsAsync(settings, model.RotateVol, connectTempHumiEvenIfDisabled: true);
        RefreshStatus();
        ResetChannelStates();
        await RefreshSupplyReadoutAsync();
        DebugNotice = errors.Count == 0
            ? Loc.T(_hw.UseMock ? "MsgDebugMockReady" : "MsgDebugAllReady", _hw.UseMock ? "Mock debug devices connected." : "All debug serial devices connected.")
            : Loc.F("MsgDebugOfflineSummary", "{0} device(s) not connected. Check the port settings on System & Ports, then press Link Card / Read again.",
                errors.Count);
    }

    public async Task CleanupAsync()
    {
        // 离开调试页前先关掉程控电源输出，再断开串口，避免输出悬空
        await TryTurnOffSuppliesAsync();
        ResetChannelStates();
        await _hw.DisconnectAllAsync();
        RefreshStatus();
    }

    private async Task TryTurnOffSuppliesAsync()
    {
        try
        {
            if (_hw.PowerSupply.IsConnected)
            {
                await _hw.PowerSupply.SetOutputAsync(false);
                PowerSupplyOutputOn = false;
            }
        }
        catch { /* 清理阶段尽力关断 */ }

        try
        {
            if (_hw.AcPowerSource.IsConnected)
            {
                await _hw.AcPowerSource.SetOutputAsync(false);
                AcPowerSourceOutputOn = false;
            }
        }
        catch { /* 清理阶段尽力关断 */ }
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

        IsPowerSupplyConnected = _hw.PowerSupply.IsConnected;
        PowerSupplyConnectionText = Loc.T(IsPowerSupplyConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsPowerSupplyConnected ? "Connected" : "Disconnected");

        IsAcPowerSourceConnected = _hw.AcPowerSource.IsConnected;
        AcPowerSourceConnectionText = Loc.T(IsAcPowerSourceConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsAcPowerSourceConnected ? "Connected" : "Disconnected");
    }

    // ── 程控电源调试命令 ─────────────────────────────────────────────

    [RelayCommand]
    private async Task ReadSupplyAsync() => await RefreshSupplyReadoutAsync();

    private async Task RefreshSupplyReadoutAsync()
    {
        try
        {
            if (_hw.PowerSupply.IsConnected)
            {
                var psu = await _hw.PowerSupply.ReadAsync();
                if (psu.HasValue)
                {
                    PowerSupplyOutputOn = psu.Value.IsOutputOn;
                    PowerSupplyReadout = $"{psu.Value.OutputVoltage:0.00} V / {psu.Value.OutputCurrent:0.00} A / {(psu.Value.IsOutputOn ? "ON" : "OFF")}";
                }
                else
                {
                    PowerSupplyReadout = "ERR";
                }
            }
            else
            {
                PowerSupplyReadout = "—";
            }

            if (_hw.AcPowerSource.IsConnected)
            {
                var ac = await _hw.AcPowerSource.ReadAsync();
                if (ac.HasValue)
                {
                    AcPowerSourceOutputOn = ac.Value.IsOutputOn;
                    AcPowerSourceReadout = $"{ac.Value.VoltageRms:0.0} V / {ac.Value.Frequency:0.0} Hz / {ac.Value.CurrentRms:0.00} A / {(ac.Value.IsOutputOn ? "ON" : "OFF")}";
                }
                else
                {
                    AcPowerSourceReadout = "ERR";
                }
            }
            else
            {
                AcPowerSourceReadout = "—";
            }
        }
        catch (Exception ex)
        {
            DebugNotice = Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand]
    private async Task ToggleSupplyAsync(string kind)
    {
        bool isPsu = string.Equals(kind, "psu", StringComparison.OrdinalIgnoreCase);
        if (isPsu ? !_hw.PowerSupply.IsConnected : !_hw.AcPowerSource.IsConnected)
        {
            DebugNotice = Loc.T("MsgSupplyNotConnected", "No programmable supply connected.");
            return;
        }

        bool currentlyOn = isPsu ? PowerSupplyOutputOn : AcPowerSourceOutputOn;
        if (currentlyOn)
        {
            try
            {
                bool off = isPsu
                    ? await _hw.PowerSupply.SetOutputAsync(false)
                    : await _hw.AcPowerSource.SetOutputAsync(false);
                DebugNotice = off
                    ? Loc.T("MsgSupplyOffOk", "Programmable supply output OFF.")
                    : Loc.T("MsgSupplyOnFailed", "Programmable supply control failed.");
            }
            catch (Exception ex)
            {
                DebugNotice = Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message);
            }
            finally
            {
                await RefreshSupplyReadoutAsync();
            }
            return;
        }

        double voltage = ParseSupplyNumber(SupplyVoltageSetpoint);
        double frequency = ParseSupplyNumber(SupplyFrequencySetpoint);
        double current = ParseSupplyNumber(SupplyCurrentLimit);
        if (voltage <= 0 || current <= 0 || (!isPsu && frequency <= 0))
        {
            DebugNotice = Loc.T("MsgSupplyInvalidSetpoint", "Enter valid voltage / frequency / current setpoints.");
            return;
        }

        if (ConfirmSupplyOutputHandler != null && !await ConfirmSupplyOutputHandler(true)) return;

        try
        {
            // 互锁：先关闭另一台电源输出，再设定并开启目标输出
            if (isPsu && _hw.AcPowerSource.IsConnected)
                await _hw.AcPowerSource.SetOutputAsync(false);
            if (!isPsu && _hw.PowerSupply.IsConnected)
                await _hw.PowerSupply.SetOutputAsync(false);

            bool ok;
            if (isPsu)
            {
                ok = await _hw.PowerSupply.SetVoltageAsync(voltage)
                     && await _hw.PowerSupply.SetCurrentAsync(current)
                     && await _hw.PowerSupply.SetOutputAsync(true);
            }
            else
            {
                ok = await _hw.AcPowerSource.SetFrequencyAsync(frequency)
                     && await _hw.AcPowerSource.SetVoltageAsync(voltage)
                     && await _hw.AcPowerSource.SetMaxCurrentAsync(current)
                     && await _hw.AcPowerSource.SetOutputAsync(true);
            }

            DebugNotice = ok
                ? Loc.T("MsgSupplyOnOk", "Programmable supply output ON.")
                : Loc.T("MsgSupplyOnFailed", "Programmable supply control failed.");
        }
        catch (Exception ex)
        {
            DebugNotice = Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message);
        }
        finally
        {
            await RefreshSupplyReadoutAsync();
        }
    }

    private static double ParseSupplyNumber(string? text)
        => double.TryParse(text?.Trim(), System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.InvariantCulture, out double v)
           || double.TryParse(text?.Trim(), System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.CurrentCulture, out v)
            ? v
            : 0;

    private static string FormatLastReadText()
        => Loc.F("MsgDebugLastRead", "Last successful read: {0}", DateTime.Now.ToString("HH:mm:ss"));

    private void ResetChannelStates()
    {
        Channel1State = DebugChannelState.Unknown;
        Channel2State = DebugChannelState.Unknown;
        Channel3State = DebugChannelState.Unknown;
        Channel4State = DebugChannelState.Unknown;
        Channel5State = DebugChannelState.Unknown;
        Channel6State = DebugChannelState.Unknown;
        Channel7State = DebugChannelState.Unknown;
        Channel8State = DebugChannelState.Unknown;
        Input1State = DebugChannelState.Unknown;
        Input2State = DebugChannelState.Unknown;
        Input3State = DebugChannelState.Unknown;
        Input4State = DebugChannelState.Unknown;
        Input5State = DebugChannelState.Unknown;
        Input6State = DebugChannelState.Unknown;
        Input7State = DebugChannelState.Unknown;
        Input8State = DebugChannelState.Unknown;
    }

    /// <summary>按 FC01/FC02 回读 8 路输出（Y1~Y8）与 8 路输入（X1~X8）的实际状态。</summary>
    [RelayCommand]
    private async Task ReadIoStateAsync()
    {
        try
        {
            if (!_hw.IO.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.IO.ConnectAsync(settings.Com4I4D);
            }
            if (!_hw.IO.IsConnected)
            {
                DebugNotice = Loc.T("MsgLinkCardFirst", "Please link 4I4D card first.");
                return;
            }

            var inputs = await _hw.IO.ReadInputsAsync();
            var outputs = await _hw.IO.ReadOutputsAsync();
            if (inputs == null || outputs == null)
            {
                DebugNotice = Loc.T("MsgIoStateReadFail", "Failed to read IO state.");
                return;
            }

            Input1State = ToDebugState(inputs, 0);
            Input2State = ToDebugState(inputs, 1);
            Input3State = ToDebugState(inputs, 2);
            Input4State = ToDebugState(inputs, 3);
            Input5State = ToDebugState(inputs, 4);
            Input6State = ToDebugState(inputs, 5);
            Input7State = ToDebugState(inputs, 6);
            Input8State = ToDebugState(inputs, 7);
            Channel1State = ToDebugState(outputs, 0);
            Channel2State = ToDebugState(outputs, 1);
            Channel3State = ToDebugState(outputs, 2);
            Channel4State = ToDebugState(outputs, 3);
            Channel5State = ToDebugState(outputs, 4);
            Channel6State = ToDebugState(outputs, 5);
            Channel7State = ToDebugState(outputs, 6);
            Channel8State = ToDebugState(outputs, 7);
            DebugNotice = Loc.T("MsgIoStateRead", "IO state read.");
        }
        catch (Exception ex)
        {
            DebugNotice = Loc.F("MsgIoStateReadError", "IO state read error: {0}", ex.Message);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    private static DebugChannelState ToDebugState(bool[] states, int index)
        => index < states.Length && states[index] ? DebugChannelState.On : DebugChannelState.Off;

    private void SetChannelState(int channel, bool on)
    {
        var state = on ? DebugChannelState.On : DebugChannelState.Off;
        switch (channel)
        {
            case 1: Channel1State = state; break;
            case 2: Channel2State = state; break;
            case 3: Channel3State = state; break;
            case 4: Channel4State = state; break;
            case 5: Channel5State = state; break;
            case 6: Channel6State = state; break;
            case 7: Channel7State = state; break;
            case 8: Channel8State = state; break;
        }
    }

    /// <summary>按通道映射刷新 Y1~Y8 / X1~X8 的显示标签（未分配功能的通道显示「备用」）。</summary>
    public void ApplyIoMapping(IoChannelMapping map)
    {
        _ioMap = map;
        var outLabels = new string[IoChannelMapping.OutputChannelCount];
        var inLabels = new string[IoChannelMapping.InputChannelCount];
        string spare = Loc.T("IoFuncSpare", "Spare");
        for (int i = 0; i < outLabels.Length; i++) outLabels[i] = $"Y{i + 1} {spare}";
        for (int i = 0; i < inLabels.Length; i++) inLabels[i] = $"X{i + 1} {spare}";

        void SetOut(int channel, string key, string fallback)
        {
            if (channel >= 1 && channel <= outLabels.Length)
                outLabels[channel - 1] = $"Y{channel} {Loc.T(key, fallback)}";
        }
        void SetIn(int channel, string key, string fallback)
        {
            if (channel >= 1 && channel <= inLabels.Length)
                inLabels[channel - 1] = $"X{channel} {Loc.T(key, fallback)}";
        }

        SetOut(map.DcPower, "IoFuncDcPower", "DC power");
        SetOut(map.AcPower, "IoFuncAcPower", "AC power");
        SetOut(map.OpenCylinder, "IoFuncOpenCylinder", "Open cylinder");
        SetOut(map.EtaCylinder, "IoFuncEtaCylinder", "Efficiency cylinder");
        SetOut(map.YellowLight, "IoFuncYellowLight", "Yellow light");
        SetOut(map.GreenLight, "IoFuncGreenLight", "Green light");
        SetOut(map.RedLight, "IoFuncRedLight", "Red light");
        SetOut(map.Buzzer, "IoFuncBuzzer", "Buzzer");

        SetIn(map.EmergencyStop, "IoFuncEmergencyStop", "Emergency stop");
        SetIn(map.LeftStart, "IoFuncLeftStart", "Left-hand start");
        SetIn(map.RightStart, "IoFuncRightStart", "Right-hand start");

        Channel1Label = outLabels[0];
        Channel2Label = outLabels[1];
        Channel3Label = outLabels[2];
        Channel4Label = outLabels[3];
        Channel5Label = outLabels[4];
        Channel6Label = outLabels[5];
        Channel7Label = outLabels[6];
        Channel8Label = outLabels[7];
        Input1Label = inLabels[0];
        Input2Label = inLabels[1];
        Input3Label = inLabels[2];
        Input4Label = inLabels[3];
        Input5Label = inLabels[4];
        Input6Label = inLabels[5];
        Input7Label = inLabels[6];
        Input8Label = inLabels[7];
    }

    public string GetChannelLabel(int channel) => channel switch
    {
        1 => Channel1Label,
        2 => Channel2Label,
        3 => Channel3Label,
        4 => Channel4Label,
        5 => Channel5Label,
        6 => Channel6Label,
        7 => Channel7Label,
        8 => Channel8Label,
        _ => $"Y{channel}"
    };

    /// <summary>按当前映射判断两个气缸通道（全开气缸 / 效率气缸）是否有任一路仍处于开启状态。</summary>
    public bool IsCylinderChannelOn()
    {
        var states = new[]
        {
            Channel1State, Channel2State, Channel3State, Channel4State,
            Channel5State, Channel6State, Channel7State, Channel8State
        };
        bool On(int channel) => channel >= 1 && channel <= states.Length && states[channel - 1] == DebugChannelState.On;
        return On(_ioMap.OpenCylinder) || On(_ioMap.EtaCylinder);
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
        await SetChannelAsync(channelStr, !IsChannelOnState(ch));
    }

    private bool IsChannelOnState(int channel) => channel switch
    {
        1 => IsChannel1On,
        2 => IsChannel2On,
        3 => IsChannel3On,
        4 => IsChannel4On,
        5 => IsChannel5On,
        6 => IsChannel6On,
        7 => IsChannel7On,
        8 => IsChannel8On,
        _ => false
    };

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

        // 直流供电与交流供电互锁：另一路仍开启时不允许直接打开，必须先关闭另一路
        if (on && _ioMap.IsSupplyChannel(ch))
        {
            int other = ch == _ioMap.DcPower ? _ioMap.AcPower : _ioMap.DcPower;
            if (IsChannelOnState(other))
            {
                DebugNotice = Loc.T("MsgSupplyInterlock",
                    "DC supply and AC supply are interlocked — turn off the other supply first.");
                return;
            }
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
