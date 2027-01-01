using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// “本页说明”正文视图：与用户手册共用 <see cref="GuideContentParser"/>（唯一正文源为 Help*Body 资源），
/// 负责节跳转胶囊、按字号缩放渲染正文。窗口外壳（标题、字号按钮、关闭、打开完整手册）由 PageGuideWindow 承担。
/// </summary>
public partial class PageGuideView : UserControl
{
    public const double MinFontScale = 0.8;
    public const double MaxFontScale = 1.4;
    private const double BaseLineHeight = 20;

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(string), typeof(PageGuideView),
        new PropertyMetadata(string.Empty, OnBodyChanged));

    public static readonly DependencyProperty FontScaleProperty = DependencyProperty.Register(
        nameof(FontScale), typeof(double), typeof(PageGuideView),
        new PropertyMetadata(1.0, OnFontScaleChanged, CoerceFontScale));

    private double _headerFontSize = 13;
    private double _bodyFontSize = 12;

    public PageGuideView()
    {
        InitializeComponent();
        RebuildBody(keepScroll: false);
    }

    public string Body
    {
        get => (string)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public double FontScale
    {
        get => (double)GetValue(FontScaleProperty);
        set => SetValue(FontScaleProperty, value);
    }

    private static object CoerceFontScale(DependencyObject d, object baseValue)
    {
        double value = baseValue is double raw && !double.IsNaN(raw) && !double.IsInfinity(raw) ? raw : 1.0;
        return Math.Round(Math.Clamp(value, MinFontScale, MaxFontScale), 2);
    }

    private static void OnBodyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((PageGuideView)d).RebuildBody(keepScroll: false);

    private static void OnFontScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((PageGuideView)d).RebuildBody(keepScroll: true);

    private void RebuildBody(bool keepScroll)
    {
        if (BodyPanel == null) return;

        double scrollOffset = keepScroll ? BodyScroll.VerticalOffset : 0;
        _headerFontSize = ResolveFontSize("FontSize.Caption", 13);
        _bodyFontSize = ResolveFontSize("FontSize.CaptionSmall", 12);

        BodyPanel.Children.Clear();
        SectionChips.Children.Clear();

        bool firstSection = true;
        int sectionCount = 0;
        foreach (var block in GuideContentParser.Parse(Body))
        {
            switch (block.Kind)
            {
                case GuideBlockKind.Section:
                    var header = AddSectionHeader(block.Text, firstSection);
                    AddSectionChip(block.Text, header);
                    firstSection = false;
                    sectionCount++;
                    break;
                case GuideBlockKind.Bullet:
                    AddEntry(block.Text);
                    break;
                case GuideBlockKind.Step:
                    AddParagraph(block.Text, GuideContentParser.StepPrefixLength(block.Text));
                    break;
                default:
                    AddParagraph(block.Text);
                    break;
            }
        }

        SectionChips.Visibility = sectionCount > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (keepScroll && scrollOffset > 0)
        {
            // 字号变化会重建正文，布局完成后再恢复滚动位置，避免跳回顶部。
            Dispatcher.BeginInvoke(
                new Action(() => BodyScroll.ScrollToVerticalOffset(scrollOffset)),
                DispatcherPriority.Loaded);
        }
        else
        {
            BodyScroll.ScrollToTop();
        }
    }

    private double ResolveFontSize(string key, double fallback)
    {
        if (TryFindResource(key) is double size && size > 0) return size;
        if (Application.Current?.TryFindResource(key) is double appSize && appSize > 0) return appSize;
        return fallback;
    }

    private TextBlock AddSectionHeader(string text, bool first)
    {
        var header = new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            FontSize = _headerFontSize * FontScale,
            Margin = new Thickness(0, first ? 0 : 12, 0, 6)
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
        BodyPanel.Children.Add(header);
        return header;
    }

    private void AddSectionChip(string heading, TextBlock header)
    {
        string label = GuideContentParser.SectionLabel(heading);
        if (label.Length == 0) return;

        var chip = new Button { Content = label };
        if (TryFindResource("GuideSectionChipStyle") is Style style) chip.Style = style;
        chip.Click += (_, _) => ScrollToHeader(header);
        SectionChips.Children.Add(chip);
    }

    private void ScrollToHeader(TextBlock header)
    {
        try
        {
            Point position = header.TransformToAncestor(BodyPanel).Transform(new Point(0, 0));
            BodyScroll.ScrollToVerticalOffset(Math.Max(0, position.Y - 2));
        }
        catch (InvalidOperationException)
        {
            header.BringIntoView();
        }
    }

    private void AddParagraph(string text, int boldPrefixLength = 0)
    {
        var content = CreateBodyText();
        content.Margin = new Thickness(0, 0, 0, 6);

        if (boldPrefixLength > 0 && boldPrefixLength < text.Length)
        {
            content.Inlines.Add(new Run(text[..boldPrefixLength]) { FontWeight = FontWeights.SemiBold });
            content.Inlines.Add(new Run(text[boldPrefixLength..]));
        }
        else
        {
            content.Text = text;
        }

        BodyPanel.Children.Add(content);
    }

    private TextBlock CreateBodyText()
    {
        var content = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = _bodyFontSize * FontScale,
            LineHeight = BaseLineHeight * FontScale
        };
        content.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
        return content;
    }

    private void AddEntry(string text)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bullet = new TextBlock
        {
            Text = "•",
            FontWeight = FontWeights.Bold,
            FontSize = _bodyFontSize * FontScale,
            VerticalAlignment = VerticalAlignment.Top
        };
        bullet.SetResourceReference(TextBlock.ForegroundProperty, "Brush.InfoDeep");
        Grid.SetColumn(bullet, 0);

        var content = CreateBodyText();

        int split = text.IndexOf('：');
        if (split < 0) split = text.IndexOf(':');
        if (split > 0 && split < text.Length - 1)
        {
            content.Inlines.Add(new Run(text[..(split + 1)]) { FontWeight = FontWeights.SemiBold });
            content.Inlines.Add(new Run(text[(split + 1)..]));
        }
        else
        {
            content.Text = text;
        }

        Grid.SetColumn(content, 1);
        row.Children.Add(bullet);
        row.Children.Add(content);
        BodyPanel.Children.Add(row);
    }
}
