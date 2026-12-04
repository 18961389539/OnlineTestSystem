using System.Windows;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

public partial class CalibrationWindow : Window
{
    public CalibrationWindow(CalibrationViewModel vm, double currentVoltage, double ratedVoltageFallback = 220)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync(currentVoltage, ratedVoltageFallback);
    }

    private void OnReturnClick(object sender, RoutedEventArgs e) => Close();
}
