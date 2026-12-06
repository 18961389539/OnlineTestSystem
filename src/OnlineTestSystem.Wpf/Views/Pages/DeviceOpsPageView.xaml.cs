using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class DeviceOpsPageView : UserControl
{
    /// <summary>清空事件等敏感操作需要管理员；由 MainWindow 注入。</summary>
    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public DeviceOpsPageView()
    {
        InitializeComponent();
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: DeviceOpsViewModel vm } viewer && vm.AutoScrollLog)
            viewer.ScrollToEnd();
    }

    public void Bind(DeviceOpsViewModel viewModel)
    {
        DataContext = viewModel;
        viewModel.EnsureAdminUnlocked = EnsureAdminUnlocked;
    }
}
