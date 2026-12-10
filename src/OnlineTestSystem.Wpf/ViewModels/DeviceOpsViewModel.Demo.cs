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
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// DeviceOpsViewModel 的演示数据部分（partial 拆分）。
/// </summary>
public partial class DeviceOpsViewModel
{
    private async Task RefreshDemoInfoAsync()
    {
        if (_demo == null)
        {
            DemoInfoText = string.Empty;
            return;
        }

        var info = await _demo.GetInfoAsync();
        DemoInfoText = info.HasData
            ? Loc.F("MsgDemoInfo", "{0} demo record(s) · {1} ~ {2}",
                info.RecordCount, info.From!.Value.ToString("d"), info.To!.Value.ToString("d"))
            : Loc.T("MsgDemoNone", "No demo records.");
    }

    [RelayCommand]
    private async Task GenerateDemoDataAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_demo == null)
        {
            UiNotifier.Warning(Loc.T("MsgDemoUnavailable", "Demo data service is unavailable."));
            return;
        }

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.F("MsgDemoGenerateConfirm",
                "Generate demo records for {0} day(s), about {1} per day? They will appear in history and quality statistics and can be cleared at any time.",
                DemoDays, DemoRecordsPerDay),
            Loc.T("BtnGenerateDemoData", "Generate demo data"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        DemoBusy = true;
        try
        {
            var result = await _demo.GenerateAsync(new DemoDataOptions(DemoDays, DemoRecordsPerDay));
            await RefreshDemoInfoAsync();
            UiNotifier.Success(Loc.F("MsgDemoGenerated",
                "Generated {0} demo record(s): {1} OK / {2} NG.", result.Records, result.Ok, result.Ng));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.GenerateDemoData, "testrecord",
                    detail: $"{result.Records} record(s) generated, {result.Ok} OK, {result.Ng} NG");
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgDemoFailed", "Demo data operation failed: {0}", ex.Message));
        }
        finally
        {
            DemoBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearDemoDataAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_demo == null)
        {
            UiNotifier.Warning(Loc.T("MsgDemoUnavailable", "Demo data service is unavailable."));
            return;
        }

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.T("MsgDemoClearConfirm",
                "Remove all demo records (SN starting with DEMO-)? Real records are not affected."),
            Loc.T("BtnClearDemoData", "Clear demo data"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        DemoBusy = true;
        try
        {
            int removed = await _demo.ClearAsync();
            await RefreshDemoInfoAsync();
            UiNotifier.Success(Loc.F("MsgDemoCleared", "Removed {0} demo record(s).", removed));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.ClearDemoData, "testrecord",
                    detail: $"{removed} record(s) removed");
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgDemoFailed", "Demo data operation failed: {0}", ex.Message));
        }
        finally
        {
            DemoBusy = false;
        }
    }
}
