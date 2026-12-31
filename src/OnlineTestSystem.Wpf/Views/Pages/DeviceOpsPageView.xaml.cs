using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class DeviceOpsPageView : UserControl
{
    public DeviceOpsPageView()
    {
        InitializeComponent();
    }

    private void OnTroubleshootClick(object sender, RoutedEventArgs e)
    {
        HelpWindow.ShowOrActivate(Window.GetWindow(this), HelpWindow.TroubleshootingPageIndex);
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: DeviceOpsViewModel vm } viewer && vm.AutoScrollLog)
            viewer.ScrollToEnd();
    }

    public void Bind(DeviceOpsViewModel viewModel)
    {
        DataContext = viewModel;
    }
}
