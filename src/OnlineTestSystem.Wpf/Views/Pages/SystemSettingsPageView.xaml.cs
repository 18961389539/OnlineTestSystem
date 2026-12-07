using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class SystemSettingsPageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }
    public Func<Task>? ToggleThemeRequested { get; set; }
    public Action? ChangePasswordRequested { get; set; }
    public Func<Task>? OnSettingsSavedAsync { get; set; }

    public SystemSettingsPageView()
    {
        InitializeComponent();
    }

    private async void OnSaveSystemSettingsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.ConfirmCombinationAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnSettingsSavedAsync != null) await OnSettingsSavedAsync();
        }
        else
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>配置包导出：整包（机型 + 标定 + 运行 + 标签），不含测试记录与班次产量。</summary>
    private async void OnExportConfigClick(object sender, RoutedEventArgs e)
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var dialog = new SaveFileDialog
        {
            Filter = ConfigPackageConstants.FileFilter,
            DefaultExt = ConfigPackageConstants.FileExtension,
            FileName = $"Config_{DateTime.Now:yyyyMMdd_HHmm}{ConfigPackageConstants.FileExtension}",
            InitialDirectory = Directory.Exists(App.ExportDirectory) ? App.ExportDirectory : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var service = GetServices().GetRequiredService<ConfigPackageService>();
            await service.ExportAsync(dialog.FileName, ReportTextsProvider.SoftwareVersion);
            UiNotifier.Success(Loc.F("MsgConfigExported", "Configuration exported: {0}", Path.GetFileName(dialog.FileName)));

            var logger = GetServices().GetService<AuditLogger>();
            if (logger != null)
                await logger.LogAsync(AuditActions.ExportConfigPackage, Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigExportFailed", "Export failed: {0}", ex.Message),
                Loc.T("TitleExportError", "Export Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    /// <summary>配置包导入：先校验 → 预览变更 → 勾选范围 → 自动备份 → 按名合并。</summary>
    private async void OnImportConfigClick(object sender, RoutedEventArgs e)
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var dialog = new OpenFileDialog
        {
            Filter = ConfigPackageConstants.FileFilter,
            DefaultExt = ConfigPackageConstants.FileExtension,
            InitialDirectory = Directory.Exists(App.ExportDirectory) ? App.ExportDirectory : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var package = await ConfigPackageService.ReadAsync(dialog.FileName);
            var issues = ConfigPackageService.Validate(package);
            if (issues.Count > 0)
            {
                string detail = string.Join(Environment.NewLine,
                    issues.Take(12).Select(ConfigPackageText.DescribeIssue));
                UiNotifier.ShowDialog(
                    Window.GetWindow(this),
                    Loc.F("MsgConfigInvalid", "Configuration package is invalid:\n{0}", detail),
                    Loc.T("TitleValidation", "Validation"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            string version = ReportTextsProvider.SoftwareVersion;
            var service = GetServices().GetRequiredService<ConfigPackageService>();
            var preview = await service.PreviewAsync(package, version);

            var window = new ConfigPackageWindow(preview) { Owner = Window.GetWindow(this) };
            if (window.ShowDialog() != true) return;

            string backupDir = Path.Combine(
                string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
                "ConfigBackup");
            var result = await service.ImportAsync(package, window.SelectedScope, backupDir, version);

            var logger = GetServices().GetService<AuditLogger>();
            if (logger != null)
            {
                await logger.LogAsync(AuditActions.ImportConfigPackage, Path.GetFileName(dialog.FileName),
                    after: new
                    {
                        window.SelectedScope,
                        result.ModelsAdded,
                        result.ModelsUpdated,
                        result.CalibrationsSaved,
                        result.BackupPath
                    });
            }

            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigImported",
                    "Import finished.\nModels added: {0}\nModels updated: {1}\nCalibrations: {2}\n\nPrevious configuration backed up to:\n{3}",
                    result.ModelsAdded, result.ModelsUpdated, result.CalibrationsSaved, result.BackupPath),
                Loc.T("TitleNotice", "Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            if (OnSettingsSavedAsync != null) await OnSettingsSavedAsync();
            if (DataContext is ModelSettingsViewModel vm) await vm.LoadAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigImportFailed", "Import failed: {0}", ex.Message),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static IServiceProvider GetServices()
        => (Application.Current as App)?.Services
           ?? throw new InvalidOperationException("Application services are not available.");

    private async void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        if (ToggleThemeRequested != null) await ToggleThemeRequested();
    }
    private void OnChangePasswordClick(object sender, RoutedEventArgs e) => ChangePasswordRequested?.Invoke();

    /// <summary>语言下拉选中即预览切换，不必先找到顶部"保存"（保存仍需管理员权限）。</summary>
    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (string.IsNullOrWhiteSpace(vm.SelectedLanguage)) return;
        App.ApplyLanguage(vm.SelectedLanguage);
    }
}
