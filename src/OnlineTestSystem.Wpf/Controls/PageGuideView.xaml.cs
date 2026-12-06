using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Controls;

public partial class PageGuideView : UserControl
{
    private static HelpWindow? _helpWindow;

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(string), typeof(PageGuideView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ManualPageIndexProperty = DependencyProperty.Register(
        nameof(ManualPageIndex), typeof(int), typeof(PageGuideView),
        new PropertyMetadata(-1, OnManualPageIndexChanged));

    public PageGuideView()
    {
        InitializeComponent();
        UpdateManualButton();
    }

    public string Body
    {
        get => (string)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public int ManualPageIndex
    {
        get => (int)GetValue(ManualPageIndexProperty);
        set => SetValue(ManualPageIndexProperty, value);
    }

    private static void OnManualPageIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((PageGuideView)d).UpdateManualButton();

    private void UpdateManualButton()
    {
        if (ManualButton != null)
        {
            ManualButton.Visibility = ManualPageIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnOpenManualClick(object sender, RoutedEventArgs e)
    {
        if (_helpWindow is { IsLoaded: true })
        {
            _helpWindow.SelectPage(ManualPageIndex);
            _helpWindow.Activate();
            return;
        }

        _helpWindow = new HelpWindow(ManualPageIndex) { Owner = Window.GetWindow(this) };
        _helpWindow.Closed += (_, _) => _helpWindow = null;
        _helpWindow.Show();
    }
}