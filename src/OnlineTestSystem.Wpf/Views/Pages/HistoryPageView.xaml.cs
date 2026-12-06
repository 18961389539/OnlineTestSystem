using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class HistoryPageView : UserControl
{
    private HistoryQueryViewModel? _boundVm;

    public HistoryPageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookViewModel();
        Loaded += (_, _) => HookViewModel();
    }

    private void HookViewModel()
    {
        if (ReferenceEquals(_boundVm, DataContext)) return;
        if (_boundVm != null) _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
        _boundVm = DataContext as HistoryQueryViewModel;
        if (_boundVm != null) _boundVm.PropertyChanged += OnViewModelPropertyChanged;
        ApplyColumnVisibility();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HistoryQueryViewModel.ShowMainMeasurements)
            or nameof(HistoryQueryViewModel.ShowSubMeasurements)
            or nameof(HistoryQueryViewModel.ShowExtraColumns))
            ApplyColumnVisibility();
    }

    /// <summary>
    /// DataGridColumn 不在可视化树中，ElementName 绑定不可靠；
    /// 由页面在 ViewModel 属性变化时同步各组列的可见性。
    /// 关键列（记录编号 / 条码 / 机种 / 判定）始终显示并冻结。
    /// </summary>
    private void ApplyColumnVisibility()
    {
        if (DataContext is not HistoryQueryViewModel vm) return;
        var main = vm.ShowMainMeasurements ? Visibility.Visible : Visibility.Collapsed;
        var sub = vm.ShowSubMeasurements ? Visibility.Visible : Visibility.Collapsed;
        var extra = vm.ShowExtraColumns ? Visibility.Visible : Visibility.Collapsed;

        ColOpenPowerColumn.Visibility = main;
        ColOpenCurrentColumn.Visibility = main;
        ColTestQColumn.Visibility = main;
        ColTestP2Column.Visibility = main;
        ColTestEtaColumn.Visibility = main;
        ColTestVacuumColumn.Visibility = main;

        ColCur1Column.Visibility = sub;
        ColPow1Column.Visibility = sub;
        ColQ1Column.Visibility = sub;
        ColVac1Column.Visibility = sub;

        ColAddTimeColumn.Visibility = extra;
        ColLineNumColumn.Visibility = extra;
        ColUnitColumn.Visibility = extra;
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

    private async void OnPrintReportClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not HistoryQueryViewModel vm) return;
        if (vm.SelectedRecord is not { } record)
        {
            ShowSelectRecordHint();
            return;
        }

        try
        {
            // 文案与版本在 UI 线程解析，PDF 生成放到后台，避免大表格时界面卡顿
            var texts = ReportTextsProvider.Create();
            string version = ReportTextsProvider.SoftwareVersion;
            var data = await vm.BuildReportAsync(record, texts, version);

            string exportRoot = string.IsNullOrWhiteSpace(App.ExportDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "Exports")
                : App.ExportDirectory;
            string dir = Path.Combine(exportRoot, "Reports");
            string path = Path.Combine(dir, $"{record.RecId}_{SafeFileName(record.Sn)}.pdf");

            await Task.Run(() => GetServices().GetRequiredService<PdfReportGenerator>().Generate(data, texts, path));

            var logger = GetServices().GetService<AuditLogger>();
            if (logger != null)
                await logger.LogAsync(AuditActions.PrintReport, record.RecId,
                    detail: $"{record.Sn} · {record.ModelName} · {record.TestValue}");

            var open = UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgReportGenerated", "Report generated:\n{0}\n\nOpen it now?", path),
                Loc.T("BtnPrintReport", "Print Report"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgReportFailed", "Report generation failed: {0}", ex.Message),
                Loc.T("TitleExportError", "Export Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void OnPrintLabelClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not HistoryQueryViewModel vm) return;
        if (vm.SelectedRecord is not { } record)
        {
            ShowSelectRecordHint();
            return;
        }

        try
        {
            var settings = await vm.GetRuntimeSettingsAsync();
            var options = LabelOptions.From(settings);
            var printer = GetServices().GetRequiredService<LabelPrintService>();
            var document = printer.BuildDocument(record, options);

            new LabelPreviewWindow(document, printer, options) { Owner = Window.GetWindow(this) }.ShowDialog();

            var logger = GetServices().GetService<AuditLogger>();
            if (logger != null)
                await logger.LogAsync(AuditActions.PrintLabel, record.RecId,
                    detail: $"{record.Sn} · {record.ModelName} · {record.TestValue}");
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgLabelPrintFailed", "Label print failed: {0}", ex.Message),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void OnHistoryDataGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not HistoryQueryViewModel vm || vm.SelectedRecord == null) return;
        if (vm.IsDetailOpen) return;
        if (!IsInsideDataGridRow(e.OriginalSource as DependencyObject)) return;

        if (vm.OpenDetailCommand.CanExecute(null))
            vm.OpenDetailCommand.Execute(null);
    }

    private static bool IsInsideDataGridRow(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is DataGridRow) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void ShowSelectRecordHint()
        => UiNotifier.ShowDialog(
            Window.GetWindow(this),
            Loc.T("MsgSelectRecordFirst", "Select a record in the table first."),
            Loc.T("TitleNotice", "Notice"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);

    private static IServiceProvider GetServices()
        => (Application.Current as App)?.Services
           ?? throw new InvalidOperationException("Application services are not available.");

    private static string SafeFileName(string? value)
    {
        string name = string.IsNullOrWhiteSpace(value) ? "NA" : value.Trim();
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        return name;
    }

    private void OnOpenExportFolderClick(object sender, RoutedEventArgs e)    {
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
