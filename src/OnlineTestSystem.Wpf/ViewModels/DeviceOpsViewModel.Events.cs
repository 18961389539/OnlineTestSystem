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
/// DeviceOpsViewModel 的设备事件部分（partial 拆分）。
/// </summary>
public partial class DeviceOpsViewModel
{
    private async Task RefreshEventsSafelyAsync()
    {
        try
        {
            await RefreshEventsAsync();
        }
        catch
        {
            // 后台自动刷新失败不打断页面；用户手动刷新时会看到具体错误。
        }
    }

    private async Task RefreshEventsAsync()
    {
        var list = await _repo.QueryDeviceEventsAsync(1000);
        int total = await _repo.CountDeviceEventsAsync();
        _allEvents.Clear();
        _allEvents.AddRange(list);
        _totalEventCount = total;
        ApplyEventFilter();

        LastErrorText = list.FirstOrDefault(x =>
            x.Kind == nameof(DeviceEventKind.Error) || x.Kind == nameof(DeviceEventKind.NoData))?.Message ?? string.Empty;
    }

    private void ApplyEventFilter()
    {
        string device = SelectedEventDevice?.Value ?? "ALL";
        string kind = SelectedEventKind?.Value ?? "ALL";
        string keyword = (EventKeyword ?? string.Empty).Trim();

        var filtered = _allEvents.Where(x =>
            (device == "ALL" || string.Equals(x.Device, device, StringComparison.OrdinalIgnoreCase))
            && (kind == "ALL" || string.Equals(x.Kind, kind, StringComparison.OrdinalIgnoreCase))
            && (keyword.Length == 0 || x.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase)));

        Events.Clear();
        foreach (var item in filtered) Events.Add(item);

        EventsSummary = Loc.F("OpsEventSummary", "Showing {0} / {1} · total {2}",
            Events.Count, _allEvents.Count, _totalEventCount);
    }

    partial void OnSelectedEventDeviceChanged(QualityOption<string>? value) => ApplyEventFilter();
    partial void OnSelectedEventKindChanged(QualityOption<string>? value) => ApplyEventFilter();
    partial void OnEventKeywordChanged(string value) => ApplyEventFilter();

    [RelayCommand]
    private async Task ExportEventsAsync()
    {
        if (_eventArchive == null)
        {
            UiNotifier.Warning(Loc.T("MsgEventArchiveUnavailable", "Event archive service is unavailable."));
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _eventArchive.ExportAsync(
                Path.Combine(App.ExportDirectory, "EventArchive"), Events.ToList());
            UiNotifier.Success(Loc.F("MsgEventsExported", "Exported {0} event(s) to {1}.",
                result.Count, Path.GetFileName(result.Path)));
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgEventsExportFailed", "Failed to export events: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearEventsAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.T("MsgClearEventsConfirm", "Clear all device events? This cannot be undone."),
            Loc.T("BtnClearEvents", "Clear"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        string archivedFile = string.Empty;
        int archivedCount = 0;
        if (_eventArchive != null)
        {
            try
            {
                var archive = await _eventArchive.ExportAsync(Path.Combine(App.ExportDirectory, "EventArchive"));
                archivedFile = Path.GetFileName(archive.Path);
                archivedCount = archive.Count;
            }
            catch (Exception ex)
            {
                UiNotifier.Error(Loc.F("MsgEventArchiveFailed", "Failed to archive events, clear aborted: {0}", ex.Message));
                return;
            }
        }

        try
        {
            int deleted = await _repo.ClearDeviceEventsAsync();
            await RefreshEventsAsync();

            UiNotifier.Success(_eventArchive != null
                ? Loc.F("MsgEventsArchivedAndCleared", "Archived {0} event(s) to {1} and cleared them.", archivedCount, archivedFile)
                : Loc.F("MsgEventsCleared", "Cleared {0} event(s).", deleted));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.ClearDeviceEvents, "device_event", detail: $"{deleted} event(s) removed");
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgEventsClearFailed", "Failed to clear events: {0}", ex.Message));
        }
    }
}
