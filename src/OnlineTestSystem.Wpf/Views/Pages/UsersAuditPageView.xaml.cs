using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class UsersAuditPageView : UserControl
{
    public UsersAuditPageView()
    {
        InitializeComponent();
    }

    public void Bind(UsersAuditViewModel viewModel) => DataContext = viewModel;
}
