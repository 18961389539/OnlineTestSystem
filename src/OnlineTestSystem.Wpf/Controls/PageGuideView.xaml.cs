using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Controls;

public partial class PageGuideView : UserControl
{
    private static HelpWindow? _helpWindow;
    private static readonly Regex NumberedLine = new(@"^\d+[）)]", RegexOptions.Compiled);

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(string), typeof(PageGuideView),
        new PropertyMetadata(string.Empty, OnBodyChanged));

    public static readonly DependencyProperty ManualPageIndexProperty = DependencyProperty.Register(
        nameof(ManualPageIndex), typeof(int), typeof(PageGuideView),
        new PropertyMetadata(-1, OnManualPageIndexChanged));

    public static readonly DependencyProperty BodyMaxHeightProperty = DependencyProperty.Register(
        nameof(BodyMaxHeight), typeof(double), typeof(PageGuideView), new PropertyMetadata(220d));

    public PageGuideView()
    {
        InitializeComponent();
        UpdateManualButton();
        RebuildBody();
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

    public double BodyMaxHeight
    {
        get => (double)GetValue(BodyMaxHeightProperty);
        set => SetValue(BodyMaxHeightProperty, value);
    }

    private static void OnManualPageIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((PageGuideView)d).UpdateManualButton();

    private static void OnBodyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((PageGuideView)d).RebuildBody();

    /// <summary>
    /// 说明正文支持两种格式：手册式【N】分节（按行渲染，节标题加粗），
    /// 以及旧版单行“•”条目（按符号拆分）。
    /// </summary>
    private void RebuildBody()
    {
        if (BodyPanel == null) return;

        BodyPanel.Children.Clear();
        string body = Body ?? string.Empty;
        if (string.IsNullOrWhiteSpace(body)) return;

        if (body.Contains('\n'))
        {
            var lines = body.Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool firstSection = true;
            foreach (var line in lines)
            {
                if (line.StartsWith('【') && line.IndexOf('】') > 0)
                {
                    AddSectionHeader(line, firstSection);
                    firstSection = false;
                }
                else if (line.StartsWith('·') || line.StartsWith('•'))
                {
                    AddEntry(line[1..].Trim());
                }
                else if (NumberedLine.IsMatch(line))
                {
                    int end = line.IndexOfAny(new[] { '）', ')' });
                    AddParagraph(line, end >= 0 ? end + 1 : 0);
                }
                else
                {
                    AddParagraph(line);
                }
            }
            return;
        }

        var parts = body.Split('•', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool firstDetailSection = true;
        foreach (var part in parts)
        {
            if (part.StartsWith('【') && part.IndexOf('】') > 0)
            {
                AddSectionHeader(part, firstDetailSection);
                firstDetailSection = false;
            }
            else if (NumberedLine.IsMatch(part))
            {
                int end = part.IndexOfAny(new[] { '）', ')' });
                AddParagraph(part, end >= 0 ? end + 1 : 0);
            }
            else
            {
                AddEntry(part.TrimStart('·', '•').Trim());
            }
        }
    }

    private void AddSectionHeader(string text, bool first)
    {
        var header = new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, first ? 0 : 12, 0, 6)
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
        header.SetResourceReference(TextBlock.FontSizeProperty, "FontSize.Caption");
        BodyPanel.Children.Add(header);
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
        var content = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        content.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
        content.SetResourceReference(TextBlock.FontSizeProperty, "FontSize.CaptionSmall");
        return content;
    }

    private void AddEntry(string text)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bullet = new TextBlock { Text = "•", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Top };
        bullet.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Info");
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