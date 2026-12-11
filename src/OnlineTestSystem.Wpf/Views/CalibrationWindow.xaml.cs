using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Wpf.ViewModels;

using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Views;

public partial class CalibrationWindow : Window
{
    public CalibrationWindow(CalibrationViewModel vm, double currentVoltage, double ratedVoltageFallback = 220)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync(currentVoltage, ratedVoltageFallback);
    }

    /// <summary>Esc 关闭窗口（替代原“返回”按钮）。</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (!ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _)) return;
        e.Handled = true;
        Close();
    }
}
