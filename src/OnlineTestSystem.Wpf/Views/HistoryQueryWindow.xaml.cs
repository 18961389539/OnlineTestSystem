using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

public partial class HistoryQueryWindow : Window
{
    private readonly HistoryQueryViewModel _vm;
    private readonly IServiceProvider _services;
    private bool _exportUnlocked;

    public HistoryQueryWindow(HistoryQueryViewModel vm, IServiceProvider services)
    {
        _vm = vm;
        _services = services;
        InitializeComponent();
        DataContext = vm;
    }

    /// <summary>导出全量生产数据需要管理员密码，与参数设置/Debug 的权限强度对齐。</summary>
    private bool EnsureExportUnlocked()
    {
        if (_exportUnlocked) return true;
        var repo = _services.GetRequiredService<OnlineTestRepository>();
        var login = new LoginWindow(repo) { Owner = this };
        if (login.ShowDialog() == true && login.IsAuthenticated)
        {
            _exportUnlocked = true;
            return true;
        }
        return false;
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Records.Count == 0)
        {
            MessageBox.Show(Loc.T("MsgExportNoRecords", "No records to export. Please click Query first."), Loc.T("BtnExport", "Export"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!EnsureExportUnlocked()) return;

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
            var path = await _vm.ExportToExcelAsync(dlg.FileName);
            if (!string.IsNullOrEmpty(path))
            {
                var open = MessageBox.Show(Loc.F("MsgExportOpen", "Exported successfully:\n{0}\n\nOpen file now?", path), Loc.T("BtnExport", "Export"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (open == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F("MsgExportFailed", "Export failed: {0}", ex.Message), Loc.T("TitleExportError", "Export Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>直接打开导出目录，省去在只读安装目录里翻找文件的麻烦。</summary>
    private void OnOpenExportFolderClick(object sender, RoutedEventArgs e)
    {
        string dir = string.IsNullOrWhiteSpace(App.ExportDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Exports")
            : App.ExportDirectory;

        if (!Directory.Exists(dir))
        {
            MessageBox.Show(Loc.F("MsgExportFolderMissing", "Export folder does not exist:\n{0}", dir),
                Loc.T("BtnOpenExportFolder", "Open Export Folder"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void OnReturnClick(object sender, RoutedEventArgs e) => Close();
}
