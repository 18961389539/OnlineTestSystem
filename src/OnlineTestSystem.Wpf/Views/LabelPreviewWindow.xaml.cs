using System.Windows;
using System.Windows.Documents;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

public partial class LabelPreviewWindow : Window
{
    private readonly FixedDocument _document;
    private readonly LabelPrintService _printer;
    private readonly LabelOptions _options;

    public LabelPreviewWindow(FixedDocument document, LabelPrintService printer, LabelOptions options)
    {
        InitializeComponent();

        _document = document;
        _printer = printer;
        _options = options;

        Viewer.Document = document;
        SizeText.Text = $"{options.WidthMm:0.#} × {options.HeightMm:0.#} mm";
        PrinterText.Text = string.IsNullOrWhiteSpace(options.PrinterName)
            ? Loc.T("MsgNoLabelPrinter", "No label printer configured - you will be asked when printing.")
            : Loc.F("MsgLabelPrinter", "Printer: {0}", options.PrinterName);

        Loaded += (_, _) => Viewer.FitToWidth();
    }

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (!_printer.Print(_document, _options, allowPrinterDialog: true, out var error))
        {
            if (!string.Equals(error, "cancelled", StringComparison.Ordinal))
            {
                UiNotifier.ShowDialog(
                    this,
                    Loc.F("MsgLabelPrintFailed", "Label print failed: {0}", error ?? "unknown"),
                    Loc.T("TitleError", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            return;
        }

        UiNotifier.Success(Loc.T("MsgLabelPrinted", "Label sent to printer."));
        DialogResult = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
