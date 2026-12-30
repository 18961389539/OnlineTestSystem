using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 专业报告中心：选择模板与数据范围，生成 PDF 并写入签发记录。
/// 窗口只负责参数输入与落地，所有数据装配与排版由 Data 层完成，便于单测。
/// </summary>
public partial class ReportCenterWindow : Window
{
    private readonly ProfessionalReportService _reportService;
    private readonly ProfessionalPdfReportGenerator _generator;
    private readonly SessionService _session;
    private readonly AuditLogger? _audit;
    private readonly TestRecord? _initialRecord;
    private readonly ObservableCollection<AcceptanceEditRow> _acceptanceRows = new();

    public ReportCenterWindow(
        ProfessionalReportService reportService,
        ProfessionalPdfReportGenerator generator,
        SessionService session,
        AuditLogger? audit = null,
        TestRecord? initialRecord = null,
        ReportTemplateKind initialKind = ReportTemplateKind.SingleUnitInspection)
    {
        InitializeComponent();

        _reportService = reportService;
        _generator = generator;
        _session = session;
        _audit = audit;
        _initialRecord = initialRecord;

        var labels = ProfessionalReportLabelsProvider.Create();
        var options = ReportTemplateCatalog.All
            .Select(x => new ReportTemplateOption(x.Kind, labels.TitleFor(x.Kind)))
            .ToList();
        TemplateCombo.ItemsSource = options;
        TemplateCombo.SelectedIndex = Math.Clamp((int)initialKind, 0, options.Count - 1);

        var statusColumn = AcceptanceGrid.Columns.OfType<DataGridComboBoxColumn>().FirstOrDefault();
        if (statusColumn != null)
        {
            statusColumn.ItemsSource = new[]
            {
                labels.Pass, labels.Fail, labels.Uncertain, labels.Invalid, labels.Error, labels.Skipped
            };
        }

        FromDatePicker.SelectedDate = initialRecord?.AddTime.Date ?? DateTime.Today.AddDays(-30);
        ToDatePicker.SelectedDate = initialRecord?.AddTime.Date ?? DateTime.Today;
        AcceptanceGrid.ItemsSource = _acceptanceRows;

        if (initialRecord != null)
        {
            SnBox.Text = initialRecord.Sn;
            ModelBox.Text = initialRecord.ModelName;
        }

        TemplateHintText.Text = Loc.T(
            "TipReportCenterTemplate",
            "Choose a template, scope and optional customer/project data. Generated PDFs are stored in Exports\\Reports.");
    }

    private void OnTemplateSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AcceptancePanel == null) return;
        var kind = (TemplateCombo.SelectedItem as ReportTemplateOption)?.Kind
                   ?? ReportTemplateKind.SingleUnitInspection;
        bool needsAcceptance = kind is ReportTemplateKind.FAT or ReportTemplateKind.SAT;
        AcceptancePanel.Visibility = needsAcceptance ? Visibility.Visible : Visibility.Collapsed;

        if (needsAcceptance && _acceptanceRows.Count == 0)
        {
            var labels = ProfessionalReportLabelsProvider.Create();
            foreach (var row in ProfessionalReportService.DefaultAcceptanceRows(kind))
            {
                _acceptanceRows.Add(new AcceptanceEditRow
                {
                    No = row.No,
                    Item = row.Item,
                    Requirement = row.Requirement,
                    Measured = row.Measured,
                    StatusText = labels.StatusFor(row.Status),
                    Remark = row.Remark
                });
            }
        }
    }

    private void OnAddAcceptanceClick(object sender, RoutedEventArgs e)
    {
        var labels = ProfessionalReportLabelsProvider.Create();
        _acceptanceRows.Add(new AcceptanceEditRow
        {
            No = $"ITEM-{_acceptanceRows.Count + 1:00}",
            StatusText = labels.Uncertain
        });
    }

    private void OnRemoveAcceptanceClick(object sender, RoutedEventArgs e)
    {
        if (AcceptanceGrid.SelectedItem is AcceptanceEditRow row)
            _acceptanceRows.Remove(row);
    }

    private async void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        if (TemplateCombo.SelectedItem is not ReportTemplateOption option) return;

        if (option.Kind is ReportTemplateKind.SingleUnitInspection
            or ReportTemplateKind.StandardSampleCheck
            or ReportTemplateKind.EquipmentRepeatability)
        {
            if (string.IsNullOrWhiteSpace(SnBox.Text) && _initialRecord == null)
            {
                ShowWarning(Loc.T("MsgReportNeedSn", "Enter a serial number (SN) for this template."));
                return;
            }
        }

        GenerateButton.IsEnabled = false;
        StatusText.Text = Loc.T("MsgReportGenerating", "Generating report...");

        try
        {
            DateTime from = FromDatePicker.SelectedDate ?? DateTime.Today.AddDays(-30);
            DateTime to = ToDatePicker.SelectedDate ?? DateTime.Today;
            if (to < from) (from, to) = (to, from);

            int maxRecords = int.TryParse(MaxRecordsBox.Text.Trim(), out int parsed) ? parsed : 50;
            maxRecords = Math.Clamp(maxRecords, 1, 500);

            string? recordId = option.Kind == ReportTemplateKind.SingleUnitInspection
                ? _initialRecord?.RecId
                : null;

            var acceptanceRows = _acceptanceRows
                .Select(x => new ReportAcceptanceRow(
                    x.No?.Trim() ?? string.Empty,
                    x.Item?.Trim() ?? string.Empty,
                    x.Requirement?.Trim() ?? string.Empty,
                    x.Measured?.Trim() ?? string.Empty,
                    ParseStatus(x.StatusText),
                    x.Remark?.Trim() ?? string.Empty))
                .ToList();

            var request = new ReportRequest(
                TemplateKind: option.Kind,
                From: from,
                To: to,
                RecordId: recordId,
                Sn: SnBox.Text.Trim(),
                ModelName: ModelBox.Text.Trim(),
                BatchNo: BatchBox.Text.Trim(),
                CustomerName: CustomerBox.Text.Trim(),
                ProjectName: ProjectBox.Text.Trim(),
                Remarks: RemarksBox.Text.Trim(),
                MaxRecords: maxRecords,
                AcceptanceRows: acceptanceRows);

            var texts = ReportTextsProvider.Create();
            var labels = ProfessionalReportLabelsProvider.Create();
            var data = await _reportService.BuildAsync(request, texts, _session.DisplayName);
            data = data with { ReviewerName = ReviewerBox.Text.Trim() };

            string exportRoot = string.IsNullOrWhiteSpace(App.ExportDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "Exports")
                : App.ExportDirectory;
            string directory = Path.Combine(exportRoot, "Reports");
            string path = Path.Combine(directory, $"{data.ReportNo}.pdf");

            await Task.Run(() => _generator.Generate(data, texts, labels, path));
            string hash = ProfessionalReportService.ComputeFileHash(path);
            await _reportService.IssueAsync(data, path, hash);

            if (_audit != null)
            {
                await _audit.LogAsync(
                    AuditActions.PrintReport,
                    data.ReportNo,
                    detail: $"template={data.TemplateKind}; records={data.Products.Count}; reviewer={data.ReviewerName}");
            }

            StatusText.Text = Loc.F("MsgReportGenerated", "Report generated:\n{0}", path);
            var open = UiNotifier.ShowDialog(
                this,
                Loc.F("MsgReportGenerated", "Report generated:\n{0}\n\nOpen it now?", path),
                Loc.T("BtnGenerateReport", "Generate report"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.F("MsgReportFailed", "Report generation failed: {0}", ex.Message);
            UiNotifier.ShowDialog(
                this,
                Loc.F("MsgReportFailed", "Report generation failed: {0}", ex.Message),
                Loc.T("TitleExportError", "Export Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            GenerateButton.IsEnabled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void ShowWarning(string message)
    {
        StatusText.Text = message;
        UiNotifier.ShowDialog(this, message, Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static ReportItemStatus ParseStatus(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ReportItemStatus.Uncertain;
        string value = text.Trim();
        if (Enum.TryParse(value, ignoreCase: true, out ReportItemStatus status)) return status;
        return value switch
        {
            "OK" or "PASS" or "Pass" => ReportItemStatus.Pass,
            "NG" or "FAIL" or "Fail" => ReportItemStatus.Fail,
            _ => ReportItemStatus.Uncertain
        };
    }

    public sealed record ReportTemplateOption(ReportTemplateKind Kind, string Name);

    public sealed class AcceptanceEditRow
    {
        public string No { get; set; } = string.Empty;
        public string Item { get; set; } = string.Empty;
        public string Requirement { get; set; } = string.Empty;
        public string Measured { get; set; } = string.Empty;
        public string StatusText { get; set; } = "Uncertain";
        public string Remark { get; set; } = string.Empty;
    }
}