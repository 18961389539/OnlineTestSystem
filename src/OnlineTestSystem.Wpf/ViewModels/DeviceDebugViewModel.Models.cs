using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>调试页「设备连接与串口」表格的一行：连接状态、串口参数、最近读取/耗时/错误。</summary>
public partial class DebugDeviceConnectionItem : ObservableObject
{
    public DeviceKind Device { get; }
    public string Name { get; }

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _portText = string.Empty;
    [ObservableProperty] private string _lastReadText = string.Empty;
    [ObservableProperty] private string _durationText = "—";
    [ObservableProperty] private string _lastErrorText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(LastErrorText);
    partial void OnLastErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    public DebugDeviceConnectionItem(DeviceKind device, string name)
    {
        Device = device;
        Name = name;
        LastReadText = Loc.T("MsgDebugNeverRead", "Not read yet");
    }
}

/// <summary>IO 输入变化事件：时间、通道（含映射功能名）、新状态。</summary>
public sealed record DebugInputEventItem(string TimeText, string ChannelText, string StateText, string Summary);

/// <summary>按功能名称测试 IO 的开关项（如「绿灯 · Y6」）。</summary>
public partial class DebugIoFunctionItem : ObservableObject
{
    public string Key { get; }
    public int Channel { get; }
    public string DisplayText { get; }

    [ObservableProperty] private bool _isOn;

    public DebugIoFunctionItem(string key, int channel, string displayText)
    {
        Key = key;
        Channel = channel;
        DisplayText = displayText;
    }
}

/// <summary>实时趋势可选指标。Selector 从采样记录中取该指标的值。</summary>
public sealed record DebugTrendMetricOption(
    string Key, string Label, string Unit, Func<DebugTrendSample, double?> Selector);

/// <summary>程控电源输出自动断电时长选项（0 = 不定时）。</summary>
public sealed record DebugAutoOffOption(int Seconds, string Label);

/// <summary>调试页一次采样（实时趋势 / 会话录制 / CSV 导出共用）。</summary>
public sealed record DebugTrendSample(
    DateTime Time,
    double? PressureKpa = null,
    double? TemperatureC = null,
    double? HumidityPct = null,
    double? AtmosphericPressureKpa = null,
    double? VoltageV = null,
    double? CurrentA = null,
    double? PowerW = null,
    double? FrequencyHz = null,
    double? PsuVoltageV = null,
    double? PsuCurrentA = null,
    bool? PsuOutputOn = null,
    double? AcVoltageV = null,
    double? AcFrequencyHz = null,
    double? AcCurrentA = null,
    bool? AcOutputOn = null,
    int? IoInputMask = null,
    int? IoOutputMask = null);

/// <summary>会话录制条目：操作事件或一次采样，按发生顺序写入 CSV。</summary>
public sealed record DebugSessionEntry(DateTime Time, bool IsEvent, string Detail, DebugTrendSample? Sample);
