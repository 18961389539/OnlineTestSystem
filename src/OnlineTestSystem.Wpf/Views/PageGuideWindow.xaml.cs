using System.Windows;

namespace OnlineTestSystem.Wpf.Views;

public partial class PageGuideWindow : Window
{
    public PageGuideWindow()
    {
        InitializeComponent();
    }

    public void Apply(string body, int manualPageIndex)
    {
        Guide.Body = body;
        Guide.ManualPageIndex = manualPageIndex;
    }
}
