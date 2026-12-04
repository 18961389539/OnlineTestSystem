using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class HistoryPageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public HistoryPageView()
    {
        InitializeComponent();
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not HistoryQueryViewModel vm) return;

        var unavailableReason = vm.GetExportUnavailableReason();
        if (unavailableReason != null)
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), unavailableReason, Loc.T("BtnExport", "Export"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var dlg = new SaveFileDialog
        {
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            FileName = $"{DateTime.Now:yyyyMMddHHmmss}.xlsx",
            InitialDirectory = Directory.Exists(App.ExportDirectory)
                ? App.ExportDirectory
                : AppContext.BaseDirectory
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var path = await vm.ExportToExcelAsync(dlg.FileName);
            if (!string.IsNullOrEmpty(path))
            {
                UiNotifier.Success(Loc.F("MsgExported", "Exported to {0}", Path.GetFileName(path)));
                var open = UiNotifier.ShowDialog(
                    Window.GetWindow(this),
                    Loc.F("MsgExportOpen", "Exported successfully:\n{0}\n\nOpen file now?", path),
                    Loc.T("BtnExport", "Export"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (open == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            else
            {
                UiNotifier.ShowDialog(Window.GetWindow(this), vm.StatusText, Loc.T("BtnExport", "Export"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), Loc.F("MsgExportFailed", "Export failed: {0}", ex.Message), Loc.T("TitleExportError", "Export Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenExportFolderClick(object sender, RoutedEventArgs e)
    {
        string dir = string.IsNullOrWhiteSpace(App.ExportDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Exports")
            : App.ExportDirectory;

        if (!Directory.Exists(dir))
        {
            UiNotifier.ShowDialog(Window.GetWindow(this),
                Loc.F("MsgExportFolderMissing", "Export folder does not exist:\n{0}", dir),
                Loc.T("BtnOpenExportFolder", "Open Export Folder"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }
}
