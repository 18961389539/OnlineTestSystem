using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 顶栏“本页说明”按钮：说明内容不在页面内常驻，点击后用独立窗口显示。
/// 所有页面共用一个说明窗口；外壳顶栏按当前页切换 Body / PageTitle / ManualPageIndex。
/// </summary>
public partial class PageGuideButton : UserControl
{
    private static PageGuideWindow? _window;
    private static PageGuideButton? _source;

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(string), typeof(PageGuideButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty PageTitleProperty = DependencyProperty.Register(
        nameof(PageTitle), typeof(string), typeof(PageGuideButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty ManualPageIndexProperty = DependencyProperty.Register(
        nameof(ManualPageIndex), typeof(int), typeof(PageGuideButton),
        new PropertyMetadata(-1, OnContentChanged));

    public PageGuideButton()
    {
        InitializeComponent();
    }

    public string Body
    {
        get => (string)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public string PageTitle
    {
        get => (string)GetValue(PageTitleProperty);
        set => SetValue(PageTitleProperty, value);
    }

    public int ManualPageIndex
    {
        get => (int)GetValue(ManualPageIndexProperty);
        set => SetValue(ManualPageIndexProperty, value);
    }

    /// <summary>语言切换会更新 DynamicResource，已打开的说明窗口同步刷新。</summary>
    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var button = (PageGuideButton)d;
        if (ReferenceEquals(_source, button) && _window is { IsLoaded: true })
        {
            _window.Apply(button.Body, button.ManualPageIndex, button.PageTitle);
        }
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        _source = this;

        if (_window is { IsLoaded: true })
        {
            _window.Apply(Body, ManualPageIndex, PageTitle);
            _window.Activate();
            return;
        }

        _window = new PageGuideWindow { Owner = Window.GetWindow(this) };
        _window.Apply(Body, ManualPageIndex, PageTitle);
        _window.Closed += (_, _) =>
        {
            _window = null;
            _source = null;
        };
        _window.Show();
    }
}
