using System.Windows;
using System.Windows.Controls;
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
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (res != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                BarcodeBox.Focus();
            }
        };
    }

    private void OnBarcodeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtError.Visibility == Visibility.Visible)
            TxtError.Visibility = Visibility.Collapsed;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var val = BarcodeBox.Text.Trim();
        if (string.IsNullOrEmpty(val))
        {
            TxtError.Visibility = Visibility.Visible;
            BarcodeBox.Focus();
            BarcodeBox.SelectAll();
            return;
        }
        _confirmed = true;
        BarcodeValue = val;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
