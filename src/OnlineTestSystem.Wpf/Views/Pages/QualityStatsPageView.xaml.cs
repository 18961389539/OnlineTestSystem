using System.Windows.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class QualityStatsPageView : UserControl
{
    public QualityStatsPageView()
    {
        InitializeComponent();
    }

    public void Bind(QualityStatsViewModel viewModel) => DataContext = viewModel;
}
