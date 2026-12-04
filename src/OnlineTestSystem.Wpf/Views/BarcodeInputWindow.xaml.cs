using System.Windows;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

public partial class BarcodeInputWindow : Window
{
    private bool _confirmed;
    public string BarcodeValue { get; private set; } = string.Empty;

    public BarcodeInputWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => BarcodeBox.Focus();
        Closing += (_, e) =>
        {
            if (_confirmed) return;
            var res = UiNotifier.ShowDialog(
                this,
                Loc.T("MsgBarcodeDiscard", "Barcode is required when 'Use Barcode' is enabled.\nDiscard saving this test record?"),
                Loc.T("TitleBarcodeRequired", "Barcode Required"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                BarcodeBox.Focus();
            }
        };
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var val = BarcodeBox.Text.Trim();
        if (string.IsNullOrEmpty(val))
        {
            UiNotifier.ShowDialog(this, Loc.T("MsgBarcodeEmpty", "Barcode is empty, please input barcode."), Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            BarcodeBox.Focus();
            return;
        }
        _confirmed = true;
        BarcodeValue = val;
        DialogResult = true;
        Close();
    }
}
