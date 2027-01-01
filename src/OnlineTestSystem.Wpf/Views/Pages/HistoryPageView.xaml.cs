using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;
using Serilog;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class HistoryPageView : UserControl
{
    private HistoryQueryViewModel? _boundVm;

    private bool _columnLayoutRestored;
    private HistoryGridLayout? _savedLayout;
    private sealed record HistoryColumnState(string Key, double Width, int DisplayIndex);
    private sealed record HistoryGridLayout(
        List<HistoryColumnState> Columns,
        string? SortKey,
        int? SortDirection,
        bool? ShowMainMeasurements = null,
        bool? ShowSubMeasurements = null,
        bool? ShowExtraColumns = null);

    public HistoryPageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookViewModel();
        Loaded += (_, _) =>
        {
            HookViewModel();
            RestoreColumnLayout();
        };
        IsVisibleChanged += OnIsVisibleChanged;
        Unloaded += (_, _) => SaveColumnLayout();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) SaveColumnLayout();
    }

    /// <summary>Enter 在关键词框内立即查询，Esc 关闭右侧详情；手势见 <see cref="ShortcutCatalog"/>。</summary>
    private void OnShortcutsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not HistoryQueryViewModel vm) return;
        if (!ShortcutCatalog.TryMatch(ShortcutScope.History, e, out var shortcut)) return;

        switch (shortcut.Id)
        {
            case ShortcutIds.Query when ReferenceEquals(Keyboard.FocusedElement, KeywordBox):
                if (!vm.QueryCommand.CanExecute(null)) return;
                vm.QueryCommand.Execute(null);
                e.Handled = true;
                break;
            case ShortcutIds.CloseDetail when vm.IsDetailOpen:
                vm.CloseDetailCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void RestoreColumnLayout()
    {
        if (_columnLayoutRestored) return;
        _columnLayoutRestored = true;

        try
        {
            string? json = App.LoadUiPreference("history.columns");
            if (string.IsNullOrWhiteSpace(json)) return;
            _savedLayout = JsonSerializer.Deserialize<HistoryGridLayout>(json);
            if (_savedLayout?.Columns == null) return;

            foreach (var state in _savedLayout.Columns)
            {
                var column = FindColumn(state.Key);
                if (column != null && state.Width >= 40)
                    column.Width = new DataGridLength(state.Width);
            }

            // 旧版本偏好里保存过更窄的列宽（RecId 145 / Sn 125）：本机 1920×1080@125% + 110% 界面缩放下
            // 18 位编号会被截成省略号。关键追溯列加载后统一抬到最小可读宽度；用户之后仍可继续拉宽。
            EnsureMinimumColumnWidth("RecId");
            EnsureMinimumColumnWidth("Sn");

            foreach (var state in _savedLayout.Columns.OrderBy(x => x.DisplayIndex))
            {
                var column = FindColumn(state.Key);
                if (column == null) continue;
                if (state.DisplayIndex >= 0 && state.DisplayIndex < HistoryDataGrid.Columns.Count)
                    column.DisplayIndex = state.DisplayIndex;
            }

            ApplySavedSort();
            ApplySavedColumnVisibility();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Restore history column layout failed");
        }
    }

    private void ApplySavedSort()
    {
        if (_savedLayout?.SortKey is not { Length: > 0 } sortKey
            || _savedLayout.SortDirection is not int direction
            || direction is < 0 or > 1)
            return;

        var sortColumn = FindColumn(sortKey);
        if (sortColumn == null || HistoryDataGrid.ItemsSource is not ICollectionView view) return;

        sortColumn.SortDirection = (ListSortDirection)direction;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(sortKey, (ListSortDirection)direction));
        }
    }

    /// <summary>恢复列分组显示开关（旧偏好没有这些字段时保持默认）。</summary>
    private void ApplySavedColumnVisibility()
    {
        if (_savedLayout == null || DataContext is not HistoryQueryViewModel vm) return;
        if (_savedLayout.ShowMainMeasurements is bool main) vm.ShowMainMeasurements = main;
        if (_savedLayout.ShowSubMeasurements is bool sub) vm.ShowSubMeasurements = sub;
        if (_savedLayout.ShowExtraColumns is bool extra) vm.ShowExtraColumns = extra;
        ApplyColumnVisibility();
    }

    private void SaveColumnLayout()
    {
        if (!_columnLayoutRestored || HistoryDataGrid == null || HistoryDataGrid.Columns.Count == 0) return;

        try
        {
            var columns = HistoryDataGrid.Columns
                .Select(column => (Column: column, Key: GetColumnKey(column)))
                .Where(item => !string.IsNullOrWhiteSpace(item.Key))
                .Select(item => new HistoryColumnState(
                    item.Key!,
                    item.Column.ActualWidth > 0 ? item.Column.ActualWidth : item.Column.Width.Value,
                    item.Column.DisplayIndex))
                .ToList();

            var sortColumn = HistoryDataGrid.Columns.FirstOrDefault(column => column.SortDirection != null);
            string? sortKey = sortColumn == null ? null : GetColumnKey(sortColumn);
            int? sortDirection = sortColumn?.SortDirection is ListSortDirection direction ? (int)direction : null;
            var vm = DataContext as HistoryQueryViewModel;
            var layout = new HistoryGridLayout(
                columns, sortKey, sortDirection,
                vm?.ShowMainMeasurements, vm?.ShowSubMeasurements, vm?.ShowExtraColumns);
            _savedLayout = layout;
            App.SaveUiPreference("history.columns", JsonSerializer.Serialize(layout));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Save history column layout failed");
        }
    }

    private DataGridColumn? FindColumn(string key)
        => HistoryDataGrid.Columns.FirstOrDefault(column =>
            string.Equals(GetColumnKey(column), key, StringComparison.Ordinal));

    /// <summary>旧版列宽偏好迁移用：关键追溯列在 110% 字号下不被截断的最小宽度（DIP）。</summary>
    internal static double MinimumReadableColumnWidth(string key) => key switch
    {
        "RecId" => 175,
        "Sn" => 160,
        _ => 0
    };

    private void EnsureMinimumColumnWidth(string key)
    {
        double minimum = MinimumReadableColumnWidth(key);
        if (minimum <= 0) return;
        var column = FindColumn(key);
        if (column != null && column.Width.Value < minimum)
            column.Width = new DataGridLength(minimum);
    }

    private static string? GetColumnKey(DataGridColumn column)
    {
        if (column is DataGridBoundColumn { Binding: Binding binding })
            return binding.Path?.Path;
        if (!string.IsNullOrWhiteSpace(column.SortMemberPath)) return column.SortMemberPath;
        return column.Header as string;
    }

    private void HookViewModel()
    {
        if (ReferenceEquals(_boundVm, DataContext)) return;
        if (_boundVm != null) _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
        _boundVm = DataContext as HistoryQueryViewModel;
        if (_boundVm != null) _boundVm.PropertyChanged += OnViewModelPropertyChanged;
        ApplyColumnVisibility();
        ApplySavedSort();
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

    private void OnExportClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ExportAsync, Loc.T("BtnExport", "Export"));

    private async Task ExportAsync()
    {
        if (DataContext is not HistoryQueryViewModel vm) return;

        var unavailableReason = vm.GetExportUnavailableReason();
        if (unavailableReason != null)
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), unavailableReason, Loc.T("BtnExport", "Export"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 导出全部匹配且命中数很大时先二次确认，避免误操作触发长时间大导出。
        if (vm.ExportAllMatching && vm.TotalRecordCount > HistoryQueryViewModel.ExportConfirmThreshold)
        {
            var proceed = UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgExportConfirmLarge", "This will export {0} record(s) and may take a while. Continue?", vm.TotalRecordCount),
                Loc.T("BtnExport", "Export"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (proceed != MessageBoxResult.Yes) return;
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
                // 导出动作写入审计日志，与打印报告/标签保持一致的可追溯口径。
                var logger = GetServices().GetService<AuditLogger>();
                if (logger != null)
                    await logger.LogAsync(AuditActions.ExportRecords, Path.GetFileName(path),
                        detail: $"rows={vm.TotalRecordCount}; scope={(vm.ExportAllMatching ? "all" : "visible")}");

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

    /// <summary>打开专业报告中心。批量/点检/重复性/标定/FAT/SAT 模板都可以从这里选择数据范围。</summary>
    private void OnReportCenterClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(OpenReportCenterAsync, Loc.T("BtnReportCenter", "Report Center"));

    private async Task OpenReportCenterAsync()
    {
        if (DataContext is not HistoryQueryViewModel vm) return;

        var record = await vm.GetSelectedRecordAsync();
        if (record == null)
        {
            ShowSelectRecordHint();
            return;
        }

        var services = GetServices();
        var window = new ReportCenterWindow(
            services.GetRequiredService<ProfessionalReportService>(),
            services.GetRequiredService<ProfessionalPdfReportGenerator>(),
            services.GetService<AuditLogger>(),
            record)
        {
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
    }

    private void OnPrintReportClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(PrintReportAsync, Loc.T("BtnPrintReport", "Print Report"));

    private async Task PrintReportAsync()
    {
        if (DataContext is not HistoryQueryViewModel vm) return;
        var record = await vm.GetSelectedRecordAsync();
        if (record == null)
        {
            ShowSelectRecordHint();
            return;
        }

        try
        {
            // 文案与版本在 UI 线程解析，数据装配与 PDF 生成放到后台，避免界面卡顿。
            var texts = ReportTextsProvider.Create();
            var labels = ProfessionalReportLabelsProvider.Create();
            var services = GetServices();
            var reportService = services.GetRequiredService<ProfessionalReportService>();
            var data = await reportService.BuildAsync(
                new ReportRequest(
                    ReportTemplateKind.SingleUnitInspection,
                    record.AddTime,
                    record.AddTime,
                    RecordId: record.RecId),
                texts,
                LocalUser.DisplayName);

            string exportRoot = string.IsNullOrWhiteSpace(App.ExportDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "Exports")
                : App.ExportDirectory;
            string dir = Path.Combine(exportRoot, "Reports");
            string path = Path.Combine(dir, $"{data.ReportNo}.pdf");

            await Task.Run(() => services.GetRequiredService<ProfessionalPdfReportGenerator>()
                .Generate(data, texts, labels, path));
            string hash = ProfessionalReportService.ComputeFileHash(path);
            await reportService.IssueAsync(data, path, hash);

            var logger = services.GetService<AuditLogger>();
            if (logger != null)
                await logger.LogAsync(AuditActions.PrintReport, record.RecId,
                    detail: $"{data.ReportNo} · {record.Sn} · {record.ModelName} · {record.TestValue}");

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

    private void OnPrintLabelClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(PrintLabelAsync, Loc.T("BtnPrintLabel", "Print Label"));

    private async Task PrintLabelAsync()
    {
        if (DataContext is not HistoryQueryViewModel vm) return;
        var record = await vm.GetSelectedRecordAsync();
        if (record == null)
        {
            ShowSelectRecordHint();
            return;
        }

        try
        {
            var settings = await vm.GetRuntimeSettingsAsync();
            var model = await vm.GetModelByNameAsync(record.ModelName);
            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            double width = snapshot?.LabelWidthMm is > 0
                ? snapshot.LabelWidthMm
                : model?.LabelWidthMm ?? 60;
            double height = snapshot?.LabelHeightMm is > 0
                ? snapshot.LabelHeightMm
                : model?.LabelHeightMm ?? 40;
            var options = LabelOptions.From(settings.LabelPrinterName, width, height);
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
        if (DataContext is not HistoryQueryViewModel vm || vm.SelectedRow == null) return;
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
