using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Controls;

public partial class PageHeaderView : UserControl
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(PageHeaderView));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PageHeaderView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(PageHeaderView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty GuideBodyProperty = DependencyProperty.Register(
        nameof(GuideBody), typeof(string), typeof(PageHeaderView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty GuidePageIndexProperty = DependencyProperty.Register(
        nameof(GuidePageIndex), typeof(int), typeof(PageHeaderView), new PropertyMetadata(-1));

    public static readonly DependencyProperty TitleSuffixProperty = DependencyProperty.Register(
        nameof(TitleSuffix), typeof(object), typeof(PageHeaderView));

    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(object), typeof(PageHeaderView));

    public PageHeaderView()
    {
        InitializeComponent();
    }

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string? GuideBody
    {
        get => (string?)GetValue(GuideBodyProperty);
        set => SetValue(GuideBodyProperty, value);
    }

    public int GuidePageIndex
    {
        get => (int)GetValue(GuidePageIndexProperty);
        set => SetValue(GuidePageIndexProperty, value);
    }

    public object? TitleSuffix
    {
        get => GetValue(TitleSuffixProperty);
        set => SetValue(TitleSuffixProperty, value);
    }

    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }
}