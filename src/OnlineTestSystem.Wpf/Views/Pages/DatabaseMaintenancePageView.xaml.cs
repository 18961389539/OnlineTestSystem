using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

/// <summary>数据库维护中心页面（单机模式不再做角色/权限校验）。</summary>
public partial class DatabaseMaintenancePageView : UserControl
{
    public DatabaseMaintenancePageView()
    {
        InitializeComponent();
    }

    public void Bind(DatabaseMaintenanceViewModel vm)
    {
        DataContext = vm;
    }
}
