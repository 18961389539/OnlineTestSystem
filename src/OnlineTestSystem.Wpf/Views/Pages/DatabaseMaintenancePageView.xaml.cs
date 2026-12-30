using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

/// <summary>数据库维护中心页面。所有操作权限统一由主窗口注入的 EnsureAdminUnlocked 校验。</summary>
public partial class DatabaseMaintenancePageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public DatabaseMaintenancePageView()
    {
        InitializeComponent();
    }

    public void Bind(DatabaseMaintenanceViewModel vm)
    {
        DataContext = vm;
        vm.EnsureAdminUnlocked = EnsureAdminUnlocked == null ? null : () => EnsureAdminUnlocked();
    }
}