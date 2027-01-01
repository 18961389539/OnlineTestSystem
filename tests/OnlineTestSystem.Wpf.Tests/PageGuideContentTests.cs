using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// “本页说明”与用户手册的守门测试。
/// 回归背景：
/// 1) 说明与手册曾各自维护一份正文（Guide*Body / Help*Body），内容与格式逐渐漂移；
///    现在统一以 Help*Body 为唯一正文源，由 GuideContentParser 同时驱动两处；
/// 2) XAML 资源加载会把换行归一成空格，正文必须用 "•"（U+2022）分隔节/条目；
/// 3) 单机免登录改造后，说明与手册不得再出现角色/口令/权限文案；
/// 4) 帮助菜单曾把 WorkbenchPage 枚举值直接当手册页索引，页面与章节错位。
/// </summary>
[Collection(WpfCollection.Name)]
public class PageGuideContentTests(WpfDispatcherFixture ui)
{
    private static readonly string[] Languages = ["zh-CN", "en-US", "de-DE"];

    private static readonly string[] PageBodyKeys =
    [
        "HelpTestBenchBody", "HelpHistoryBody", "HelpModelsBody", "HelpCalibrationBody",
        "HelpSystemBody", "HelpDeviceOpsBody", "HelpQualityBody", "HelpDatabaseMaintenanceBody"
    ];

    private static readonly string[] LegacyGuideKeys =
    [
        "GuideTestBenchBody", "GuideHistoryBody", "GuideModelsBody", "GuideCalibrationBody",
        "GuideDeviceOpsBody", "GuideQualityBody", "GuideDatabaseMaintenanceBody", "LblSystemTipsBody",
        "HelpSecPurpose", "HelpSecFields", "HelpSecSteps", "HelpSecLimits", "HelpSecTrouble", "HelpSecFaq"
    ];

    [Fact]
    public Task ManualResources_AreSingleSource_WithNoLegacyGuideKeys()
        => ui.RunAsync(() =>
        {
            foreach (var language in Languages)
            {
                var resources = Load(language);
                var keys = resources.Keys.Cast<string>().ToList();

                foreach (var legacy in LegacyGuideKeys)
                {
                    Assert.DoesNotContain(legacy, keys);
                }
                Assert.DoesNotContain(keys, k =>
                    k.StartsWith("Guide", StringComparison.Ordinal) && k.EndsWith("Body", StringComparison.Ordinal));
                Assert.DoesNotContain(keys, k => k.StartsWith("HelpSec", StringComparison.Ordinal));

                foreach (var pageKey in PageBodyKeys)
                {
                    Assert.Contains(pageKey, keys);
                }
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void XamlFiles_DoNotReferenceRemovedLegacyGuideKeys()
    {
        var xamlFiles = TestRepoPaths.XamlFiles();
        foreach (var file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            foreach (var legacy in LegacyGuideKeys)
            {
                Assert.False(content.Contains(legacy, StringComparison.Ordinal),
                    $"{Path.GetFileName(file)} 仍引用已删除的说明键 {legacy}");
            }
        }
    }

    [Fact]
    public Task ManualResources_UseBulletSeparators_WithNoGluedEntries()
        => ui.RunAsync(() =>
        {
            foreach (var language in Languages)
            {
                var resources = Load(language);
                foreach (var key in resources.Keys.Cast<string>().Where(IsManualBodyKey))
                {
                    string text = (string)resources[key];
                    var fail = $"{language}/{key}";

                    Assert.DoesNotContain('\n', text);
                    var parts = text.Split('•', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    Assert.NotEmpty(parts);

                    int headerMarkers = Regex.Matches(text, @"【\d+】").Count;
                    var headerParts = parts.Where(p => p.StartsWith('【')).ToList();
                    Assert.Equal(headerMarkers, headerParts.Count);
                    Assert.All(headerParts, h =>
                    {
                        Assert.Matches(@"^【\d+】[^【]*$", h);
                        Assert.True(h.Length <= 40, $"{fail}: 节标题过长（{h.Length} 字）：{h[..Math.Min(40, h.Length)]}");
                    });

                    // 每条条目只能有一个起首的 “·”；正文中出现第二个 “·” 说明两条被黏成了一条。
                    foreach (var part in parts.Where(p => p.Contains('·')))
                    {
                        Assert.True(part[0] == '·' && part.IndexOf('·', 1) < 0,
                            $"{fail}: 条目黏连或格式异常：{part[..Math.Min(60, part.Length)]}");
                    }
                }
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task ManualBodies_RenderInPageGuide_WithoutLosingText()
        => ui.RunAsync(() =>
        {
            foreach (var language in Languages)
            {
                var resources = Load(language);
                foreach (var key in resources.Keys.Cast<string>().Where(IsManualBodyKey))
                {
                    string source = (string)resources[key];
                    var view = new PageGuideView { Body = source };
                    var fail = $"{language}/{key}";

                    int expectedHeaders = Regex.Matches(source, @"【\d+】").Count;
                    var headers = view.BodyPanel.Children.OfType<TextBlock>()
                        .Where(t => t.FontWeight == FontWeights.SemiBold && t.Text.StartsWith('【'))
                        .ToList();
                    Assert.Equal(expectedHeaders, headers.Count);
                    Assert.True(expectedHeaders >= 5, $"{fail}: 节数异常 {expectedHeaders}");
                    Assert.All(headers, h => Assert.True(h.Text.Length <= 40,
                        $"{fail}: 整段正文被当成节标题：{h.Text[..Math.Min(40, h.Text.Length)]}"));

                    string rendered = StripForCompare(string.Concat(
                        view.BodyPanel.Children.Cast<DependencyObject>().Select(CollectText)));
                    string expected = StripForCompare(source);
                    Assert.Equal(expected, rendered);

                    // 节跳转胶囊数量与节标题一一对应，标签去掉【N】编号。
                    var chips = view.SectionChips.Children.OfType<Button>().ToList();
                    Assert.Equal(expectedHeaders, chips.Count);
                    Assert.All(chips, chip =>
                    {
                        string label = Assert.IsType<string>(chip.Content);
                        Assert.False(label.StartsWith('【'));
                        Assert.False(string.IsNullOrWhiteSpace(label));
                        Assert.NotNull(chip.Style);
                    });
                    Assert.Equal(expectedHeaders > 1 ? Visibility.Visible : Visibility.Collapsed,
                        view.SectionChips.Visibility);
                }
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task PageGuideView_FontScale_RescalesBodyAndClampsRange()
        => ui.RunAsync(() =>
        {
            var resources = Load("zh-CN");
            var view = new PageGuideView { Body = (string)resources["HelpTestBenchBody"] };
            var headerBefore = view.BodyPanel.Children.OfType<TextBlock>().First();
            double sizeBefore = headerBefore.FontSize;

            view.FontScale = 1.3;
            var headerAfter = view.BodyPanel.Children.OfType<TextBlock>().First();
            Assert.Equal(Math.Round(sizeBefore * 1.3, 1), headerAfter.FontSize, 1);
            Assert.Equal(Regex.Matches((string)resources["HelpTestBenchBody"], @"【\d+】").Count,
                view.SectionChips.Children.Count);

            view.FontScale = 5;
            Assert.Equal(PageGuideView.MaxFontScale, view.FontScale);
            view.FontScale = 0.1;
            Assert.Equal(PageGuideView.MinFontScale, view.FontScale);

            return Task.CompletedTask;
        });

    [Fact]
    public Task GuideContentParser_ParsesSectionsAndPlainText_ForAllManualBodies()
        => ui.RunAsync(() =>
        {
            foreach (var language in Languages)
            {
                var resources = Load(language);
                foreach (var key in resources.Keys.Cast<string>().Where(IsManualBodyKey))
                {
                    string source = (string)resources[key];
                    var fail = $"{language}/{key}";

                    var sections = GuideContentParser.ParseSections(source);
                    int expectedSections = Regex.Matches(source, @"【\d+】").Count;
                    Assert.Equal(expectedSections, sections.Count);
                    Assert.All(sections, s =>
                    {
                        Assert.Matches(@"^【\d+】[^【]*$", s.Heading);
                        Assert.True(s.Heading.Length <= 40);
                        Assert.NotEmpty(s.Blocks);
                    });
                    Assert.Equal(StripForCompare(source), StripForCompare(string.Join(" ", sections.Select(s => s.SearchText))));
                    Assert.Equal(StripForCompare(source), StripForCompare(GuideContentParser.ToPlainText(source)));
                }
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void GuideContentParser_TreatsBulletAndNewlineAsSeparators()
    {
        var blocks = GuideContentParser.Parse("【1】用途\n段落\n· 条目一\n· 条目二\n1）步骤");

        Assert.Collection(blocks,
            b => Assert.Equal((GuideBlockKind.Section, "【1】用途"), (b.Kind, b.Text)),
            b => Assert.Equal((GuideBlockKind.Paragraph, "段落"), (b.Kind, b.Text)),
            b => Assert.Equal((GuideBlockKind.Bullet, "条目一"), (b.Kind, b.Text)),
            b => Assert.Equal((GuideBlockKind.Bullet, "条目二"), (b.Kind, b.Text)),
            b => Assert.Equal((GuideBlockKind.Step, "1）步骤"), (b.Kind, b.Text)));

        var sections = GuideContentParser.ParseSections("【1】用途\n段落\n· 条目一");
        var section = Assert.Single(sections);
        Assert.Equal("【1】用途", section.Heading);
        Assert.Equal(2, section.Blocks.Count);
        Assert.Contains("条目一", section.SearchText);
    }

    [Fact]
    public Task ManualCopy_HasNoLegacyMultiRoleTerms()
        => ui.RunAsync(() =>
        {
            var legacyTerms = new Dictionary<string, string[]>
            {
                ["zh-CN"] =
                [
                    "操作员", "质检", "管理员", "修改口令", "默认口令", "管理员密码",
                    "岗位任务卡", "权限与限制", "权限与防错", "启用与权限", "登录与权限"
                ],
                ["en-US"] =
                [
                    "Operators", "Inspector", "Administrator", "administrator",
                    "password change", "default password", "role task card",
                    "Permissions and limits", "Permissions and safety",
                    "Activation and permissions", "Sign-in and roles"
                ],
                ["de-DE"] =
                [
                    "Operatoren", "Inspector", "Administrator", "Administratoren",
                    "Passwortwechsel", "Standardpasswort", "Aufgabenkarte",
                    "Rechte und Einschränkungen", "Berechtigungen und Grenzen",
                    "Rechte und Sicherheit", "Aktivieren und Rechte", "Anmeldung und Rollen"
                ]
            };

            foreach (var language in Languages)
            {
                var resources = Load(language);
                foreach (var key in resources.Keys.Cast<string>().Where(k =>
                             IsManualBodyKey(k) || k is "TipHeaderHelpDetail" or "TipStartTrainingDetail"))
                {
                    string text = (string)resources[key];
                    foreach (var term in legacyTerms[language])
                    {
                        Assert.False(text.Contains(term, StringComparison.Ordinal),
                            $"{language}/{key}: 仍残留多角色登录版措辞「{term}」");
                    }
                }
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void HelpWindow_ManualPageMapping_MatchesEachWorkbenchPage()
    {
        var expected = new Dictionary<WorkbenchPage, string>
        {
            [WorkbenchPage.TestBench] = "HelpTestBenchBody",
            [WorkbenchPage.History] = "HelpHistoryBody",
            [WorkbenchPage.ModelSettings] = "HelpModelsBody",
            [WorkbenchPage.Calibration] = "HelpCalibrationBody",
            [WorkbenchPage.DeviceDebug] = "HelpCalibrationBody",
            [WorkbenchPage.SystemSettings] = "HelpSystemBody",
            [WorkbenchPage.DeviceOps] = "HelpDeviceOpsBody",
            [WorkbenchPage.Quality] = "HelpQualityBody",
            [WorkbenchPage.DatabaseMaintenance] = "HelpDatabaseMaintenanceBody"
        };

        var allPages = Enum.GetValues<WorkbenchPage>();
        Assert.Equal(allPages.Length, expected.Count);
        foreach (var page in allPages)
        {
            Assert.True(expected.ContainsKey(page), $"新增页面 {page} 未在手册页映射中登记");
            int index = HelpWindow.GetManualPageIndex(page);
            Assert.InRange(index, 0, 7);
            Assert.Equal(expected[page], HelpWindow.GetManualBodyKey(page));
            Assert.False(string.IsNullOrWhiteSpace(HelpWindow.GetManualTitleKey(page)));
        }
    }

    private static bool IsManualBodyKey(string key)
        => key.StartsWith("Help", StringComparison.Ordinal) && key.EndsWith("Body", StringComparison.Ordinal);

    private static ResourceDictionary Load(string language)
        => new()
        {
            Source = new Uri(
                $"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml",
                UriKind.Relative)
        };

    private static string CollectText(DependencyObject element)
    {
        switch (element)
        {
            case TextBlock block:
                return block.Inlines.Count > 0
                    ? string.Concat(block.Inlines.OfType<Run>().Select(r => r.Text))
                    : block.Text;
            case Panel panel:
                return string.Concat(panel.Children.Cast<DependencyObject>().Select(CollectText));
            case Decorator { Child: not null } decorator:
                return CollectText(decorator.Child);
            case ContentControl { Content: DependencyObject content }:
                return CollectText(content);
            default:
                return string.Empty;
        }
    }

    private static string StripForCompare(string text) => Regex.Replace(text, @"[\s·•]", string.Empty);
}
