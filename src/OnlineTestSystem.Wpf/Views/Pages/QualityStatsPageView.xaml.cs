using System.Windows.Controls;
using System.Windows.Input;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class QualityStatsPageView : UserControl
{
    public QualityStatsPageView()
    {
        InitializeComponent();
    }

    public void Bind(QualityStatsViewModel viewModel) => DataContext = viewModel;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;

        int tabIndex = e.Key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            Key.D5 or Key.NumPad5 => 4,
            _ => -1
        };
        if (tabIndex < 0 || DataContext is not QualityStatsViewModel vm) return;

        vm.SelectedTabIndex = tabIndex;
        e.Handled = true;
    }
}
