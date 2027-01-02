using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Wpf.Converters;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 设备调试页：单设备独立操作（重连/断开/读取）、串口信息、读取耗时与最近错误、现场信息复制。
/// </summary>
public partial class DeviceDebugViewModel
{
    private readonly Dictionary<DeviceKind, DebugDeviceConnectionItem> _deviceItems = new();

    public IReadOnlyList<DebugDeviceConnectionItem> DeviceConnections { get; private set; } =
        Array.Empty<DebugDeviceConnectionItem>();

    // 最近一次成功读取的数值：供实时趋势、会话录制、CSV 与现场信息共用。
    private double? _pressureKpa;
    private double? _temperatureC;
    private double? _humidityPct;
    private double? _atmosphericPressureKpa;
    private double? _voltageV;
    private double? _currentA;
    private double? _powerW;
    private double? _frequencyHz;
    private double? _psuVoltageV;
    private double? _psuCurrentA;
    private bool? _psuOutputOn;
    private double? _acVoltageV;
    private double? _acFrequencyHz;
    private double? _acCurrentA;
    private bool? _acOutputOn;

    private void InitializeConnectionItems()
    {
        var items = new[]
        {
            new DebugDeviceConnectionItem(DeviceKind.Io, "IO板卡"),
            new DebugDeviceConnectionItem(DeviceKind.Pressure, "218A"),
            new DebugDeviceConnectionItem(DeviceKind.TempHumi, "BDSWL"),
            new DebugDeviceConnectionItem(DeviceKind.Electric, "ZWD415"),
            new DebugDeviceConnectionItem(DeviceKind.PowerSupply, "PSU"),
            new DebugDeviceConnectionItem(DeviceKind.AcPowerSource, "HEC-1110")
        };
        DeviceConnections = items;
        _deviceItems.Clear();
        foreach (var item in items) _deviceItems[item.Device] = item;
    }

    private void RefreshDeviceConnectionItems(string connectedText, string disconnectedText)
    {
        foreach (var item in DeviceConnections)
        {
            bool connected = _hw.IsConnected(item.Device);
            item.IsConnected = connected;
            item.StatusText = connected ? connectedText : disconnectedText;
            item.PortText = FormatSerialParams(item.Device);
        }
    }

    /// <summary>当前生效的串口参数摘要：端口 · 波特率,校验,数据位,停止位 · 从站地址（电源附协议）。</summary>
    private string FormatSerialParams(DeviceKind kind)
    {
        if (!_hw.RuntimeParams.TryGetValue(kind, out SerialConnectionParams? parameters)
            || string.IsNullOrWhiteSpace(parameters.PortName))
        {
            string port = kind switch
            {
                DeviceKind.Io => _settings.Com4I4D,
                DeviceKind.Pressure => _settings.Com218A,
                DeviceKind.Electric => _settings.ComZWD415,
                DeviceKind.TempHumi => _settings.ComDwsp,
                DeviceKind.PowerSupply => _settings.ComPowerSupply,
                DeviceKind.AcPowerSource => _settings.ComAcPowerSource,
                _ => string.Empty
            };
            parameters = _hw.ResolveConnectionParams(kind, port, _settings.PowerSupplyProtocol);
        }

        if (string.IsNullOrWhiteSpace(parameters.PortName)) return "—";

        string parity = parameters.Parity switch
        {
            Parity.None => "N",
            Parity.Odd => "O",
            Parity.Even => "E",
            Parity.Mark => "M",
            Parity.Space => "S",
            _ => parameters.Parity.ToString()
        };
        string stop = parameters.StopBits switch
        {
            StopBits.One => "1",
            StopBits.Two => "2",
            StopBits.OnePointFive => "1.5",
            _ => parameters.StopBits.ToString()
        };
        string text = $"{parameters.PortName} · {parameters.BaudRate},{parity},{parameters.DataBits},{stop} · #{parameters.SlaveAddress}";
        if (kind == DeviceKind.PowerSupply) text += $" · {parameters.Protocol}";
        return text;
    }

    // ── 读取遥测：最近成功时间 / 本次耗时 / 最近错误 ────────────────────

    private void RecordReadSuccess(DeviceKind device, Stopwatch sw)
    {
        if (!_deviceItems.TryGetValue(device, out var item)) return;
        string text = FormatLastReadText();
        item.LastReadText = text;
        item.DurationText = FormatElapsed(sw.Elapsed);
        item.LastErrorText = string.Empty;
        switch (device)
        {
            case DeviceKind.Pressure: PressureLastReadText = text; break;
            case DeviceKind.TempHumi: EnvironmentLastReadText = text; break;
            case DeviceKind.Electric: ElectricLastReadText = text; break;
        }
    }

    private void RecordReadFailure(DeviceKind device, string error, Stopwatch? sw = null)
    {
        if (!_deviceItems.TryGetValue(device, out var item)) return;
        item.LastErrorText = error;
        if (sw != null) item.DurationText = FormatElapsed(sw.Elapsed);
    }

    private void RecordConnectionError(DeviceKind device, string error)
    {
        if (_deviceItems.TryGetValue(device, out var item)) item.LastErrorText = error;
    }

    private static string FormatElapsed(TimeSpan elapsed)
        => elapsed.TotalMilliseconds < 1000
            ? $"{elapsed.TotalMilliseconds:0} ms"
            : $"{elapsed.TotalSeconds:0.00} s";

    private string ReadFailureMessage() => Loc.T("MsgDebugReadNoResponse", "No response or timeout");

    // ── 单设备独立操作：重连 / 断开 / 读取 ─────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReconnectDeviceAsync(DeviceKind device) => RunExclusiveAsync(() => ReconnectDeviceCoreAsync(device));

    private async Task ReconnectDeviceCoreAsync(DeviceKind device, CancellationToken ct = default)
    {
        if (!_deviceItems.TryGetValue(device, out var item)) return;
        string name = item.Name;

        if (_hw.IsConnected(device))
        {
            if (HasActiveDeviceOutput(device, out string active))
            {
                SetNotice(Loc.F("MsgDebugDeviceOutputsActive",
                    "{0} still has outputs ON ({1}); turn outputs OFF before reconnecting.", name, active),
                    DebugNoticeSeverity.Warning);
                return;
            }
            try
            {
                await DisconnectDeviceInternalAsync(device);
            }
            catch (Exception ex)
            {
                item.LastErrorText = ex.Message;
                RefreshStatus();
                SetNotice(Loc.F("MsgDebugDeviceDisconnectFailed", "Failed to disconnect {0}: {1}", name, ex.Message),
                    DebugNoticeSeverity.Error);
                return;
            }
        }

        DeviceReconnectResult result;
        try
        {
            result = await _hw.ReconnectAsync(device, ct);
        }
        catch (Exception ex)
        {
            result = new DeviceReconnectResult(device, false, ex.Message);
        }

        if (!result.Success || !_hw.IsConnected(device))
        {
            string reason = ReconnectStatusText.Translate(result.Message);
            if (string.IsNullOrWhiteSpace(reason)) reason = ReadFailureMessage();
            item.LastErrorText = reason;
            RefreshStatus();
            string message = Loc.F("MsgDebugDeviceReconnectFailed", "Reconnect {0} failed: {1}", name, reason);
            SetNotice(message, DebugNoticeSeverity.Error);
            RecordOperation(message);
            return;
        }

        item.LastErrorText = string.Empty;
        if (device == DeviceKind.Io) ResetChannelStates();
        if (device == DeviceKind.Pressure && _pressureUnit != PressureUnit.KPa)
        {
            // 重连 218A 时硬件层会强制回到 kPa，界面单位同步回 kPa，避免读数单位与仪表不一致。
            _pressureUnit = PressureUnit.KPa;
            PressureUnitLabel = "kPa";
            SyncPressureUnitSelection();
        }
        RefreshStatus();
        string okMessage = Loc.F("MsgDebugDeviceReconnectOk", "{0} reconnected.", name);
        SetNotice(okMessage, DebugNoticeSeverity.Success);
        RecordOperation(okMessage);
        await ReadDeviceCoreAsync(device, announce: false);
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task DisconnectDeviceAsync(DeviceKind device) => RunExclusiveAsync(() => DisconnectDeviceCoreAsync(device, announce: true));

    private async Task DisconnectDeviceCoreAsync(DeviceKind device, bool announce)
    {
        if (!_deviceItems.TryGetValue(device, out var item)) return;
        string name = item.Name;

        if (!_hw.IsConnected(device))
        {
            if (announce)
            {
                SetNotice(Loc.F("MsgDebugDeviceNotConnected", "{0} is not connected.", name), DebugNoticeSeverity.Info);
                RefreshStatus();
            }
            return;
        }

        if (HasActiveDeviceOutput(device, out string active))
        {
            if (announce)
                SetNotice(Loc.F("MsgDebugDeviceOutputsActive",
                    "{0} still has outputs ON ({1}); turn outputs OFF before reconnecting.", name, active),
                    DebugNoticeSeverity.Warning);
            return;
        }

        try
        {
            await DisconnectDeviceInternalAsync(device);
            item.LastErrorText = string.Empty;
            if (announce)
            {
                string message = Loc.F("MsgDebugDeviceDisconnected", "{0} disconnected.", name);
                SetNotice(message, DebugNoticeSeverity.Success);
                RecordOperation(message);
            }
        }
        catch (Exception ex)
        {
            item.LastErrorText = ex.Message;
            if (announce)
                SetNotice(Loc.F("MsgDebugDeviceDisconnectFailed", "Failed to disconnect {0}: {1}", name, ex.Message),
                    DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshStatus();
        }
    }

    private async Task DisconnectDeviceInternalAsync(DeviceKind device)
    {
        switch (device)
        {
            case DeviceKind.Io:
                await _hw.IO.DisconnectAsync();
                ResetChannelStates();
                break;
            case DeviceKind.Pressure:
                await _hw.Pressure.DisconnectAsync();
                break;
            case DeviceKind.TempHumi:
                await _hw.TempHumi.DisconnectAsync();
                break;
            case DeviceKind.Electric:
                await _hw.Electric.DisconnectAsync();
                break;
            case DeviceKind.PowerSupply:
                await _hw.PowerSupply.DisconnectAsync();
                PowerSupplyOutputOn = false;
                PowerSupplyOutputState = DebugChannelState.Unknown;
                PowerSupplyReadout = "—";
                if (!AcPowerSourceOutputOn) CancelSupplyAutoOffTimer();
                break;
            case DeviceKind.AcPowerSource:
                await _hw.AcPowerSource.DisconnectAsync();
                AcPowerSourceOutputOn = false;
                AcPowerSourceOutputState = DebugChannelState.Unknown;
                AcPowerSourceReadout = "—";
                if (!PowerSupplyOutputOn) CancelSupplyAutoOffTimer();
                break;
        }
    }

    private bool HasActiveDeviceOutput(DeviceKind device, out string active)
    {
        switch (device)
        {
            case DeviceKind.Io:
                var channels = GetActiveChannelLabels();
                active = string.Join(", ", channels);
                return channels.Count > 0;
            case DeviceKind.PowerSupply:
                active = Loc.T("SupplyPlanDeviceDc", "PSU (DC)");
                return PowerSupplyOutputOn;
            case DeviceKind.AcPowerSource:
                active = Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)");
                return AcPowerSourceOutputOn;
            default:
                active = string.Empty;
                return false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadDeviceAsync(DeviceKind device) => RunExclusiveAsync(() => ReadDeviceCoreAsync(device, announce: true));

    private Task ReadDeviceCoreAsync(DeviceKind device, bool announce, CancellationToken ct = default) => device switch
    {
        DeviceKind.Io => ReadIoStateCoreAsync(announce, autoConnect: true, expandInputs: announce, ct: ct),
        DeviceKind.Pressure => ReadPressureCoreAsync(announce),
        DeviceKind.TempHumi => ReadTempHumiCoreAsync(announce),
        DeviceKind.Electric => ReadElectricCoreAsync(announce),
        DeviceKind.PowerSupply => ReadPsuOnlyCoreAsync(announce),
        DeviceKind.AcPowerSource => ReadAcOnlyCoreAsync(announce),
        _ => Task.CompletedTask
    };

    // ── 一键复制现场信息 ───────────────────────────────────────────────

    public string BuildSiteInfoText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("MsgDebugSiteInfoTitle", "Device debug site information"));
        sb.AppendLine($"{Loc.T("MsgDebugSiteInfoTime", "Time")}: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();

        sb.AppendLine($"[{Loc.T("MsgDebugSiteInfoDevices", "Devices & serial ports")}]");
        foreach (var item in DeviceConnections)
        {
            string error = string.IsNullOrWhiteSpace(item.LastErrorText) ? "-" : item.LastErrorText;
            sb.AppendLine(
                $"{item.Name} | {item.StatusText} | {item.PortText} | {item.LastReadText} | {item.DurationText} | {error}");
        }
        sb.AppendLine();

        sb.AppendLine($"[{Loc.T("MsgDebugSiteInfoReadings", "Readings")}]");
        sb.AppendLine($"218A: {PressureValue} {PressureUnitLabel}");
        sb.AppendLine($"BDSWL: {Temperature} °C / {Humidity} %RH / {AtmosphericPressure} kPa");
        sb.AppendLine($"ZWD415: {Voltage} V / {Current} A / {Power} W / {Frequency} Hz");
        sb.AppendLine($"PSU: {PowerSupplyReadout} (set {PsuVoltageSetpoint} V / {PsuCurrentLimit} A)");
        sb.AppendLine($"HEC-1110: {AcPowerSourceReadout} (set {AcVoltageSetpoint} V / {AcFrequencySetpoint} Hz / {AcCurrentLimit} A)");
        sb.AppendLine();

        sb.AppendLine($"[{Loc.T("MsgDebugSiteInfoIo", "IO channels")}]");
        sb.AppendLine($"{Loc.T("GrpOutputNode", "Outputs")}: {FormatChannelStates(GetOutputStates(), "Y")}");
        sb.AppendLine($"{Loc.T("GrpInputNode", "Inputs")}: {FormatChannelStates(GetInputStates(), "X")}");
        sb.AppendLine();

        sb.AppendLine($"[{Loc.T("MsgDebugSiteInfoInputEvents", "Recent input events")}]");
        if (InputEvents.Count == 0)
        {
            sb.AppendLine(Loc.T("MsgDebugSiteInfoNone", "None"));
        }
        else
        {
            foreach (var evt in InputEvents.Take(10)) sb.AppendLine(evt.Summary);
        }
        return sb.ToString();
    }

    private static string FormatChannelStates(DebugChannelState[] states, string prefix)
    {
        var parts = new List<string>();
        for (int i = 0; i < states.Length; i++)
        {
            string text = states[i] switch
            {
                DebugChannelState.On => "ON",
                DebugChannelState.Off => "OFF",
                _ => "N/A"
            };
            parts.Add($"{prefix}{i + 1}={text}");
        }
        return string.Join(" ", parts);
    }

    [RelayCommand]
    private void CopySiteInfo()
    {
        try
        {
            Clipboard.SetText(BuildSiteInfoText());
            SetNotice(Loc.T("MsgDebugSiteInfoCopied", "Site information copied to clipboard."), DebugNoticeSeverity.Success);
        }
        catch (Exception ex)
        {
            SetNotice(Loc.F("MsgDebugSiteInfoCopyFailed", "Copy failed: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
    }

    // ── CSV 导出 ───────────────────────────────────────────────────────

    private void ExportCsvFile(string csv, string fileNamePrefix)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"{fileNamePrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Filter = "CSV (*.csv)|*.csv|All files (*.*)|*.*",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetNotice(Loc.F("MsgDebugExportOk", "Exported: {0}", dialog.FileName), DebugNoticeSeverity.Success);
        }
        catch (Exception ex)
        {
            SetNotice(Loc.F("MsgDebugExportFailed", "Export failed: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
    }

    internal static string CsvEscape(string? value)
    {
        string text = value ?? string.Empty;
        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }
}
