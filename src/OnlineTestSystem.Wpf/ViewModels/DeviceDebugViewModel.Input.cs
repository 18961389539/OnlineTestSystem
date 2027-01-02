using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 设备调试页：IO 输入变化事件记录、按功能名称测试 IO。
/// </summary>
public partial class DeviceDebugViewModel
{
    public ObservableCollection<DebugInputEventItem> InputEvents { get; } = new();
    public ObservableCollection<DebugIoFunctionItem> IoFunctionItems { get; } = new();
    public bool HasInputEvents => InputEvents.Count > 0;

    // ── 输入通道状态与变化事件 ─────────────────────────────────────────

    private DebugChannelState GetInputState(int channel) => channel switch
    {
        1 => Input1State,
        2 => Input2State,
        3 => Input3State,
        4 => Input4State,
        5 => Input5State,
        6 => Input6State,
        7 => Input7State,
        8 => Input8State,
        _ => DebugChannelState.Unknown
    };

    private string GetInputLabel(int channel) => channel switch
    {
        1 => Input1Label,
        2 => Input2Label,
        3 => Input3Label,
        4 => Input4Label,
        5 => Input5Label,
        6 => Input6Label,
        7 => Input7Label,
        8 => Input8Label,
        _ => $"X{channel}"
    };

    private void SetInputStateField(int channel, DebugChannelState state)
    {
        switch (channel)
        {
            case 1: Input1State = state; break;
            case 2: Input2State = state; break;
            case 3: Input3State = state; break;
            case 4: Input4State = state; break;
            case 5: Input5State = state; break;
            case 6: Input6State = state; break;
            case 7: Input7State = state; break;
            case 8: Input8State = state; break;
        }
    }

    /// <summary>应用一次回读的 8 路输入：只在已知识别到「开↔关」跳变时记录事件，首次 Unknown→已知不记录。</summary>
    private void ApplyInputStates(bool[] inputs)
    {
        for (int i = 0; i < IoChannelMapping.InputChannelCount && i < inputs.Length; i++)
            UpdateInputState(i + 1, ToDebugState(inputs, i));
    }

    private void UpdateInputState(int channel, DebugChannelState next)
    {
        var current = GetInputState(channel);
        if (current == next) return;
        if (current != DebugChannelState.Unknown && next != DebugChannelState.Unknown)
            AddInputEvent(channel, next);
        SetInputStateField(channel, next);
    }

    private void AddInputEvent(int channel, DebugChannelState next)
    {
        string label = GetInputLabel(channel);
        string state = next == DebugChannelState.On
            ? Loc.T("LblChannelOn", "ON")
            : Loc.T("LblChannelOff", "OFF");
        string time = DateTime.Now.ToString("HH:mm:ss.fff");
        InputEvents.Insert(0, new DebugInputEventItem(time, label, state, $"{time}  {label} → {state}"));
        while (InputEvents.Count > 200) InputEvents.RemoveAt(InputEvents.Count - 1);
        OnPropertyChanged(nameof(HasInputEvents));
        RecordOperation($"{label} -> {state}");
    }

    [RelayCommand]
    private void ClearInputEvents()
    {
        InputEvents.Clear();
        OnPropertyChanged(nameof(HasInputEvents));
    }

    [RelayCommand]
    private void ExportInputEventsCsv()
    {
        if (InputEvents.Count == 0)
        {
            SetNotice(Loc.T("MsgDebugNoDataToExport", "No data to export."), DebugNoticeSeverity.Warning);
            return;
        }
        ExportCsvFile(BuildInputEventsCsv(), "debug-input-events");
    }

    public string BuildInputEventsCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Time,Channel,State");
        foreach (var evt in InputEvents.Reverse())
        {
            sb.AppendLine($"{CsvEscape(evt.TimeText)},{CsvEscape(evt.ChannelText)},{CsvEscape(evt.StateText)}");
        }
        return sb.ToString();
    }

    // ── 按功能名称测试 IO ──────────────────────────────────────────────

    private void RebuildIoFunctionItems()
    {
        IoFunctionItems.Clear();
        AddFunction("DcSupply", _ioMap.DcSupply, "IoFuncDcSupply", "DC");
        AddFunction("AcSupply", _ioMap.AcSupply, "IoFuncAcSupply", "AC");
        AddFunction("OpenCylinder", _ioMap.OpenCylinder, "IoFuncOpenCylinder", "Open cylinder");
        AddFunction("EtaCylinder", _ioMap.EtaCylinder, "IoFuncEtaCylinder", "Efficiency cylinder");
        AddFunction("EtaCylinder2", _ioMap.EtaCylinder2, "IoFuncEtaCylinder2", "Efficiency cylinder 2");
        AddFunction("EtaCylinder3", _ioMap.EtaCylinder3, "IoFuncEtaCylinder3", "Efficiency cylinder 3");
        AddFunction("YellowLight", _ioMap.YellowLight, "IoFuncYellowLight", "Yellow light");
        AddFunction("GreenLight", _ioMap.GreenLight, "IoFuncGreenLight", "Green light");
        AddFunction("RedLight", _ioMap.RedLight, "IoFuncRedLight", "Red light");
        AddFunction("Buzzer", _ioMap.Buzzer, "IoFuncBuzzer", "Buzzer");
        RefreshIoFunctionStates();

        void AddFunction(string key, int channel, string locKey, string fallback)
        {
            if (!IoChannelMapping.IsOutputChannel(channel)) return;
            string label = Loc.T(locKey, fallback);
            IoFunctionItems.Add(new DebugIoFunctionItem(key, channel, $"{label} · Y{channel}"));
        }
    }

    private void RefreshIoFunctionStates()
    {
        foreach (var item in IoFunctionItems)
            item.IsOn = GetChannelState(item.Channel) == DebugChannelState.On;
    }

    [RelayCommand(CanExecute = nameof(CanToggleChannel))]
    private Task ToggleIoFunctionAsync(string? key) => RunExclusiveAsync(() => ToggleIoFunctionCoreAsync(key));

    private async Task ToggleIoFunctionCoreAsync(string? key)
    {
        var item = IoFunctionItems.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
        if (item == null) return;
        bool target = GetChannelState(item.Channel) != DebugChannelState.On;
        await SetChannelCoreAsync(item.Channel.ToString(), target);
    }

    // ── 通道状态读取辅助 ───────────────────────────────────────────────

    private DebugChannelState GetChannelState(int channel) => channel switch
    {
        1 => Channel1State,
        2 => Channel2State,
        3 => Channel3State,
        4 => Channel4State,
        5 => Channel5State,
        6 => Channel6State,
        7 => Channel7State,
        8 => Channel8State,
        9 => Channel9State,
        10 => Channel10State,
        11 => Channel11State,
        12 => Channel12State,
        13 => Channel13State,
        14 => Channel14State,
        15 => Channel15State,
        16 => Channel16State,
        _ => DebugChannelState.Unknown
    };

    private DebugChannelState[] GetOutputStates() => new[]
    {
        Channel1State, Channel2State, Channel3State, Channel4State,
        Channel5State, Channel6State, Channel7State, Channel8State,
        Channel9State, Channel10State, Channel11State, Channel12State,
        Channel13State, Channel14State, Channel15State, Channel16State
    };

    private DebugChannelState[] GetInputStates() => new[]
    {
        Input1State, Input2State, Input3State, Input4State,
        Input5State, Input6State, Input7State, Input8State
    };
}
