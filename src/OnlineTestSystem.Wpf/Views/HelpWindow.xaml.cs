using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

public partial class HelpWindow : Window
{
    private sealed record SectionRef(int PageIndex, int SectionIndex, string Text, StackPanel Container, TreeViewItem Node);

    // 单机模式移除了「用户与审计」页和角色分工，手册只保留 8 个业务页面 + 通用文档。
    private static readonly string[] PageTitleKeys =
    {
        "HelpPageTestBench", "HelpPageHistory", "HelpPageModels", "HelpPageCalibration",
        "HelpPageSystem", "HelpPageDeviceOps", "HelpPageQuality",
        "HelpPageDatabaseMaintenance"
    };

    private static readonly string[] PageBodyKeys =
    {
        "HelpTestBenchBody", "HelpHistoryBody", "HelpModelsBody", "HelpCalibrationBody",
        "HelpSystemBody", "HelpDeviceOpsBody", "HelpQualityBody",
        "HelpDatabaseMaintenanceBody"
    };

    private static readonly (string TitleKey, string BodyKey)[] ExtraDocs =
    {
        ("HelpQuickStartTitle", "HelpQuickStartBody"),
        ("HelpGlossaryTitle", "HelpGlossaryBody"),
        ("HelpTroubleTitle", "HelpTroubleBody"),
        ("HelpChecklistTitle", "HelpChecklistBody"),
        ("HelpChangelogTitle", "HelpChangelogBody")
    };

    private static readonly string[] AreaKeys =
    {
        "HelpTestBenchAreas", "HelpHistoryAreas", "HelpModelsAreas", "HelpCalibrationAreas",
        "HelpSystemAreas", "HelpDeviceOpsAreas", "HelpQualityAreas",
        "HelpDatabaseMaintenanceAreas"
    };

    private sealed record DiagramBox(double X, double Y, double W, double H, string Label);

    private static readonly DiagramBox[][] DiagramLayouts =
    {
        new[]
        {
            new DiagramBox(0, 0, 600, 42, "①"),
            new DiagramBox(0, 52, 130, 188, "②"),
            new DiagramBox(140, 52, 300, 188, "③"),
            new DiagramBox(450, 52, 150, 188, "④"),
            new DiagramBox(0, 250, 600, 42, "⑤")
        },
        new[]
        {
            new DiagramBox(0, 0, 600, 36, "①"),
            new DiagramBox(0, 46, 600, 56, "②"),
            new DiagramBox(0, 112, 450, 140, "③"),
            new DiagramBox(460, 112, 140, 140, "④"),
            new DiagramBox(0, 262, 600, 30, "⑤")
        },
        new[]
        {
            new DiagramBox(0, 0, 600, 36, "①"),
            new DiagramBox(0, 46, 600, 80, "②"),
            new DiagramBox(0, 136, 600, 120, "③"),
            new DiagramBox(0, 266, 600, 28, "④")
        },
        new[]
        {
            new DiagramBox(0, 0, 295, 300, "①"),
            new DiagramBox(305, 0, 295, 300, "②")
        },
        new[]
        {
            new DiagramBox(0, 0, 340, 300, "①"),
            new DiagramBox(350, 0, 250, 140, "②"),
            new DiagramBox(350, 150, 250, 70, "③"),
            new DiagramBox(350, 230, 250, 70, "④")
        },
        new[]
        {
            new DiagramBox(0, 0, 600, 55, "①"),
            new DiagramBox(0, 65, 600, 75, "②"),
            new DiagramBox(0, 150, 600, 65, "③"),
            new DiagramBox(0, 225, 600, 35, "④"),
            new DiagramBox(0, 270, 600, 30, "⑤")
        },
        new[]
        {
            new DiagramBox(0, 0, 600, 50, "①"),
            new DiagramBox(0, 60, 600, 120, "②"),
            new DiagramBox(0, 190, 600, 110, "③")
        },
        new[]
        {
            new DiagramBox(0, 0, 600, 40, "①"),
            new DiagramBox(0, 50, 600, 60, "②"),
            new DiagramBox(0, 120, 600, 80, "③"),
            new DiagramBox(0, 210, 600, 80, "④")
        }
    };

    private readonly List<SectionRef> _sections = new();
    private readonly List<TreeViewItem> _pageNodes = new();
    private readonly List<(TreeViewItem Node, string Text, int PageIndex)> _extraNodes = new();
    private readonly List<(TextBlock Block, double BaseSize, double BaseLineHeight)> _scalableTexts = new();
    private int _currentPage;
    private double _fontScale = 1.0;
    private bool _rebuilding;
    private static HelpWindow? _instance;

    public const int QuickStartPageIndex = 8;
    public const int TroubleshootingPageIndex = 10;

    public static void ShowOrActivate(Window? owner, int pageIndex = 0)
    {
        if (_instance is { IsLoaded: true })
        {
            _instance.SelectPage(pageIndex);
            _instance.Activate();
            return;
        }

        _instance = new HelpWindow(pageIndex) { Owner = owner };
        _instance.Closed += (_, _) => _instance = null;
        _instance.Show();
    }

    public static void ShowOrActivate(Window? owner, WorkbenchPage page)
        => ShowOrActivate(owner, GetManualPageIndex(page));

    /// <summary>
    /// 工作台页面 → 手册页索引。手册页顺序与 <see cref="WorkbenchPage"/> 枚举顺序不同
    /// （手册没有单独的“设备调试”页，它与“校准与设备调试”共用第 3 页），
    /// 禁止把枚举值直接强转成索引。
    /// </summary>
    public static int GetManualPageIndex(WorkbenchPage page) => page switch
    {
        WorkbenchPage.TestBench => 0,
        WorkbenchPage.History => 1,
        WorkbenchPage.ModelSettings => 2,
        WorkbenchPage.Calibration => 3,
        WorkbenchPage.DeviceDebug => 3,
        WorkbenchPage.SystemSettings => 4,
        WorkbenchPage.DeviceOps => 5,
        WorkbenchPage.Quality => 6,
        WorkbenchPage.DatabaseMaintenance => 7,
        _ => 0
    };

    internal static string GetManualBodyKey(WorkbenchPage page) => PageBodyKeys[GetManualPageIndex(page)];

    internal static string GetManualTitleKey(WorkbenchPage page) => PageTitleKeys[GetManualPageIndex(page)];

    public HelpWindow(int pageIndex = 0)
    {
        InitializeComponent();
        BuildContent();
        ApplyFontScale(1.0);
        Loaded += (_, _) =>
        {
            SelectPage(pageIndex);
            TocTree.Focus();
            if (pageIndex >= 0 && pageIndex < _pageNodes.Count)
            {
                _pageNodes[pageIndex].Focus();
            }
        };
        PreviewKeyDown += OnPreviewKeyDown;
        App.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => App.LanguageChanged -= OnLanguageChanged;
    }

    public void SelectPage(int pageIndex)
    {
        if (ManualPanels.Children.Count == 0) return;

        pageIndex = Math.Clamp(pageIndex, 0, ManualPanels.Children.Count - 1);
        ShowPage(pageIndex);

        if (pageIndex < _pageNodes.Count)
        {
            var node = _pageNodes[pageIndex];
            node.IsExpanded = true;
            node.IsSelected = true;
            node.BringIntoView();
        }
        else
        {
            var extra = _extraNodes.FirstOrDefault(x => x.PageIndex == pageIndex);
            if (extra.Node != null)
            {
                extra.Node.IsSelected = true;
                extra.Node.BringIntoView();
            }
        }
        ManualScroll.ScrollToTop();
    }

    private void OnLanguageChanged(string language)
    {
        if (!IsLoaded) return;
        int page = _currentPage;
        BuildContent();
        ApplyFontScale(_fontScale);
        SelectPage(page);
    }

    private void BuildContent()
    {
        _rebuilding = true;
        _sections.Clear();
        _pageNodes.Clear();
        _extraNodes.Clear();
        _scalableTexts.Clear();
        TocTree.Items.Clear();
        ManualPanels.Children.Clear();
        SearchBox.Text = string.Empty;
        SearchStatus.Text = string.Empty;

        for (int pageIndex = 0; pageIndex < PageBodyKeys.Length; pageIndex++)
        {
            var pagePanel = new StackPanel { Visibility = pageIndex == 0 ? Visibility.Visible : Visibility.Collapsed };

            pagePanel.Children.Add(MakeText(Loc.T(PageTitleKeys[pageIndex], PageTitleKeys[pageIndex]),
                "FontSize.Subtitle", "Brush.TextPrimary", FontWeights.Bold, new Thickness(0, 0, 0, 8)));
            pagePanel.Children.Add(MakeText(Loc.T("HelpDiagramCaption", string.Empty),
                "FontSize.CaptionSmall", "Brush.TextMuted", FontWeights.Normal, new Thickness(0, 0, 0, 2)));
            pagePanel.Children.Add(CreateDiagram(pageIndex));
            pagePanel.Children.Add(MakeText(Loc.T(AreaKeys[pageIndex], AreaKeys[pageIndex]),
                "FontSize.Caption", "Brush.TextMuted", FontWeights.Normal, new Thickness(0, 4, 0, 10)));

            var pageNode = new TreeViewItem
            {
                Header = MakeText(Loc.T(PageTitleKeys[pageIndex], PageTitleKeys[pageIndex]),
                    "FontSize.Body", "Brush.TextPrimary", FontWeights.SemiBold, new Thickness(2, 4, 2, 4)),
                Tag = pageIndex,
                IsExpanded = true
            };

            // 页面正文与“本页说明”共用同一份 Help*Body 资源，统一由 GuideContentParser 解析。
            var text = Loc.T(PageBodyKeys[pageIndex], string.Empty);
            var sections = GuideContentParser.ParseSections(text);
            for (int sectionIndex = 0; sectionIndex < sections.Count; sectionIndex++)
            {
                var section = sections[sectionIndex];
                var sectionPanel = new StackPanel();
                sectionPanel.Children.Add(MakeText(section.Heading, "FontSize.Body", "Brush.TextPrimary",
                    FontWeights.SemiBold, new Thickness(0, 14, 0, 4)));
                foreach (var block in section.Blocks)
                {
                    string blockText = block.Kind == GuideBlockKind.Bullet ? "• " + block.Text : block.Text;
                    sectionPanel.Children.Add(MakeText(blockText, "FontSize.Body", "Brush.TextSecondary",
                        FontWeights.Normal, new Thickness(0, 0, 0, 2), 23));
                }

                pagePanel.Children.Add(sectionPanel);

                var sectionNode = new TreeViewItem
                {
                    Header = MakeText(section.Heading, "FontSize.Caption", "Brush.TextSecondary",
                        FontWeights.Normal, new Thickness(2, 3, 2, 3)),
                    Tag = null
                };

                var sectionRef = new SectionRef(pageIndex, sectionIndex, section.SearchText, sectionPanel, sectionNode);
                sectionNode.Tag = sectionRef;
                _sections.Add(sectionRef);
                pageNode.Items.Add(sectionNode);
            }

            ManualPanels.Children.Add(pagePanel);
            TocTree.Items.Add(pageNode);
            _pageNodes.Add(pageNode);
        }

        foreach (var (titleKey, bodyKey) in ExtraDocs)
        {
            var panel = new StackPanel { Visibility = Visibility.Collapsed };
            panel.Children.Add(MakeText(Loc.T(titleKey, titleKey), "FontSize.Subtitle", "Brush.TextPrimary",
                FontWeights.Bold, new Thickness(0, 0, 0, 10)));

            var text = Loc.T(bodyKey, string.Empty);
            var sections = GuideContentParser.ParseSections(text);
            for (int sectionIndex = 0; sectionIndex < sections.Count; sectionIndex++)
            {
                var section = sections[sectionIndex];
                if (section.Heading.Length > 0)
                {
                    panel.Children.Add(MakeText(section.Heading, "FontSize.Body", "Brush.TextPrimary",
                        FontWeights.SemiBold, new Thickness(0, sectionIndex == 0 ? 0 : 12, 0, 4)));
                }
                foreach (var block in section.Blocks)
                {
                    string blockText = block.Kind == GuideBlockKind.Bullet ? "• " + block.Text : block.Text;
                    panel.Children.Add(MakeText(blockText, "FontSize.Body", "Brush.TextSecondary",
                        FontWeights.Normal, new Thickness(0, 0, 0, 2), 23));
                }
            }

            int extraPageIndex = ManualPanels.Children.Count;
            var node = new TreeViewItem
            {
                Header = MakeText(Loc.T(titleKey, titleKey), "FontSize.Body", "Brush.TextPrimary",
                    FontWeights.SemiBold, new Thickness(2, 4, 2, 4)),
                Tag = extraPageIndex
            };

            ManualPanels.Children.Add(panel);
            TocTree.Items.Add(node);
            _extraNodes.Add((node, GuideContentParser.ToSearchText(text), extraPageIndex));
        }

        _rebuilding = false;
        _currentPage = 0;
    }

    private TextBlock MakeText(string text, string fontSizeKey, string brushKey,
        FontWeight weight, Thickness margin, double lineHeight = 0)
    {
        double baseSize = TryFindResource(fontSizeKey) is double size ? size : 14;

        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = weight,
            Margin = margin,
            FontSize = baseSize * _fontScale
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        if (lineHeight > 0)
        {
            block.LineHeight = lineHeight * _fontScale;
        }

        _scalableTexts.Add((block, baseSize, lineHeight));
        return block;
    }

    private void ShowPage(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= ManualPanels.Children.Count) return;

        for (int i = 0; i < ManualPanels.Children.Count; i++)
        {
            if (ManualPanels.Children[i] is UIElement panel)
            {
                panel.Visibility = i == pageIndex ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        _currentPage = pageIndex;
    }

    private void OnTocSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rebuilding || e.NewValue is not TreeViewItem item) return;

        if (item.Tag is SectionRef section)
        {
            ShowPage(section.PageIndex);
            section.Container.BringIntoView();
            return;
        }

        if (item.Tag is int index)
        {
            ShowPage(index);
            ManualScroll.ScrollToTop();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_rebuilding) return;

        string term = SearchBox.Text.Trim();
        if (term.Length == 0)
        {
            ResetSearch();
            return;
        }

        foreach (var pageNode in _pageNodes)
        {
            pageNode.Visibility = Visibility.Collapsed;
        }
        foreach (var (node, _, _) in _extraNodes)
        {
            node.Visibility = Visibility.Collapsed;
        }

        int hits = 0;
        SectionRef? firstHit = null;

        foreach (var section in _sections)
        {
            bool match = section.Text.Contains(term, StringComparison.OrdinalIgnoreCase);
            section.Node.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match)
            {
                hits++;
                firstHit ??= section;
            }
        }

        foreach (var pageNode in _pageNodes)
        {
            bool any = pageNode.Items.Cast<TreeViewItem>().Any(n => n.Visibility == Visibility.Visible);
            pageNode.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            pageNode.IsExpanded = true;
        }

        int firstExtraPage = -1;
        foreach (var (node, text, pageIndex) in _extraNodes)
        {
            bool match = text.Contains(term, StringComparison.OrdinalIgnoreCase);
            node.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match)
            {
                hits++;
                if (firstHit is null && firstExtraPage < 0)
                {
                    firstExtraPage = pageIndex;
                }
            }
        }

        SearchStatus.Text = hits > 0
            ? Loc.F("HelpSearchHits", "Hits: {0}", hits)
            : Loc.T("HelpSearchNone", "No matches");

        if (firstHit is not null)
        {
            firstHit.Node.IsSelected = true;
            firstHit.Node.BringIntoView();
        }
        else if (firstExtraPage >= 0)
        {
            ShowPage(firstExtraPage);
            var extra = _extraNodes.First(x => x.PageIndex == firstExtraPage).Node;
            extra.IsSelected = true;
            extra.BringIntoView();
        }
    }

    private void ResetSearch()
    {
        foreach (var pageNode in _pageNodes)
        {
            pageNode.Visibility = Visibility.Visible;
            pageNode.IsExpanded = true;
            foreach (var child in pageNode.Items.Cast<TreeViewItem>())
            {
                child.Visibility = Visibility.Visible;
            }
        }
        foreach (var (node, _, _) in _extraNodes)
        {
            node.Visibility = Visibility.Visible;
        }
        SearchStatus.Text = string.Empty;
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        ResetSearch();
        SearchBox.Focus();
    }

    private static Viewbox CreateDiagram(int pageIndex)
    {
        var canvas = new Canvas { Width = 600, Height = 300 };

        foreach (var box in DiagramLayouts[pageIndex])
        {
            var border = new Border
            {
                Width = box.W,
                Height = box.H,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4)
            };
            border.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceMuted");
            border.SetResourceReference(Border.BorderBrushProperty, "Brush.Divider");

            var label = new TextBlock
            {
                Text = box.Label,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            label.SetResourceReference(TextBlock.FontSizeProperty, "FontSize.Caption");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            border.Child = label;

            Canvas.SetLeft(border, box.X);
            Canvas.SetTop(border, box.Y);
            canvas.Children.Add(border);
        }

        return new Viewbox
        {
            Child = canvas,
            MaxWidth = 480,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 2)
        };
    }

    private void OnExportPdfClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = $"OnlineTestSystem-Manual-{DateTime.Now:yyyyMMdd}.pdf",
            InitialDirectory = Path.Combine(AppContext.BaseDirectory, "Exports")
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var sections = new List<ManualPdfSection>();

            foreach (var (titleKey, bodyKey) in ExtraDocs)
            {
                sections.Add(new ManualPdfSection(
                    Loc.T(titleKey, titleKey),
                    GuideContentParser.ToPlainText(Loc.T(bodyKey, string.Empty))));
            }

            for (int i = 0; i < PageBodyKeys.Length; i++)
            {
                string body = $"{Loc.T(AreaKeys[i], string.Empty)}\n\n" +
                              GuideContentParser.ToPlainText(Loc.T(PageBodyKeys[i], string.Empty));
                sections.Add(new ManualPdfSection(Loc.T(PageTitleKeys[i], PageTitleKeys[i]), body));
            }

            new ManualPdfGenerator().Generate(
                new ManualPdfData(
                    Loc.T("HelpWindowTitle", "User manual"),
                    $"{Loc.T("HelpFooterHint", string.Empty)}  {DateTime.Now:yyyy-MM-dd}",
                    sections),
                dialog.FileName);

            UiNotifier.ShowDialog(
                this,
                Loc.T("HelpExportDone", "Manual exported."),
                Loc.T("HelpWindowTitle", "User manual"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                this,
                Loc.F("HelpExportFailed", "Export failed: {0}", ex.Message),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ApplyFontScale(double scale)
    {
        _fontScale = Math.Round(Math.Clamp(scale, 0.8, 1.4), 1);

        foreach (var (block, baseSize, baseLineHeight) in _scalableTexts)
        {
            block.FontSize = baseSize * _fontScale;
            if (baseLineHeight > 0)
            {
                block.LineHeight = baseLineHeight * _fontScale;
            }
        }

        FontScaleLabel.Text = $"{_fontScale * 100:0}%";
        FontDecreaseButton.IsEnabled = _fontScale > 0.8;
        FontIncreaseButton.IsEnabled = _fontScale < 1.4;
    }

    private void OnFontDecreaseClick(object sender, RoutedEventArgs e) => ApplyFontScale(_fontScale - 0.1);

    private void OnFontIncreaseClick(object sender, RoutedEventArgs e) => ApplyFontScale(_fontScale + 0.1);

    private void OnFontResetClick(object sender, RoutedEventArgs e) => ApplyFontScale(1.0);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!ShortcutCatalog.TryMatch(ShortcutScope.Help, e, out var shortcut)) return;

        switch (shortcut.Id)
        {
            case ShortcutIds.HelpSearch:
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case ShortcutIds.HelpFontIncrease:
                ApplyFontScale(_fontScale + 0.1);
                break;
            case ShortcutIds.HelpFontDecrease:
                ApplyFontScale(_fontScale - 0.1);
                break;
            case ShortcutIds.HelpFontReset:
                ApplyFontScale(1.0);
                break;
            case ShortcutIds.HelpClose:
                Close();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}