using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class DeviceDebugPageView : UserControl
{
    public DeviceDebugPageView()
    {
        InitializeComponent();
    }

    public void BindViewModel(DeviceDebugViewModel debugVm) => DebugHost.DataContext = debugVm;
}
