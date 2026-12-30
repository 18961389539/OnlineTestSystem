using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Converters;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// DeviceOpsViewModel 的设备运维部分（partial 拆分）。
/// </summary>
public partial class DeviceOpsViewModel
{
    [RelayCommand]
    private async Task ReconnectAsync(DeviceHealthItem? item)
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (item == null) return;

        if (_engine.IsTesting)
        {
            UiNotifier.Info(Loc.T("OpsTestingHint", "A test is running; reconnect is disabled."));
            return;
        }

        var result = await _hardware.ReconnectAsync(item.Device);
        if (result.Success)
            UiNotifier.Success(Loc.F("MsgReconnectOk", "{0} reconnected.", item.Name));
        else
            UiNotifier.Warning(Loc.F("MsgReconnectFail", "{0} still offline: {1}", item.Name, ReconnectStatusText.Translate(result.Message)));

        if (_audit != null)
            await _audit.LogAsync(AuditActions.ReconnectDevice, item.Device.ToString(),
                detail: result.Success ? "ok" : result.Message, success: result.Success);

        RefreshDevices();
        await RefreshEventsAsync();
    }

    [RelayCommand]
    private async Task RunSelfTestAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_engine.IsTesting)
        {
            UiNotifier.Info(Loc.T("OpsTestingHint", "A test is running; reconnect is disabled."));
            return;
        }

        var results = await _monitor.RunSelfTestAsync();
        int ok = results.Count(x => x.Success);

        if (_audit != null)
            await _audit.LogAsync(AuditActions.DeviceSelfTest, "devices",
                detail: $"{ok}/{results.Count} online", success: ok == results.Count);

        UiNotifier.ShowDialog(
            null,
            Loc.F("MsgSelfTestResult", "Self-test finished: {0}/{1} device(s) online.\n{2}",
                ok, results.Count,
                string.Join("\n", results.Select(x => $"{DeviceLabel(x.Device)}: {(x.Success ? "OK" : ReconnectStatusText.Translate(x.Message))}"))),
            Loc.T("BtnSelfTest", "Self-test"),
            System.Windows.MessageBoxButton.OK,
            ok == results.Count ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);

        RefreshDevices();
        await RefreshEventsAsync();
    }
}
