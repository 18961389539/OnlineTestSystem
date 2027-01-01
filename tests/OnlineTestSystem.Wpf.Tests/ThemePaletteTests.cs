using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Xml.Linq;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 主题色板门禁（颜色微调后的长期约束）：
/// <list type="bullet">
/// <item>深/浅主题必须成对定义同一组画刷键，避免切换主题后某个语义色悄悄退回浅色值；</item>
/// <item>文字用语义色在各自的底色上至少达到 WCAG AA（4.5:1），小字不靠"大号字才勉强可读"；</item>
/// <item>主操作按钮（实心主色 + 白字）三个状态都保持白字可读；</item>
/// <item>HandyControl 画刷桥接在两套主题里齐全，且与语义色板逐项一致（它是唯一接管第三方模板配色的入口）。</item>
/// </list>
/// </summary>
public class ThemePaletteTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void LightAndDark_DefineTheSameBrushKeys()
    {
        var light = LoadBrushElements("Theme.xaml");
        var dark = LoadBrushElements("Theme.Dark.xaml");

        Assert.NotEmpty(light);
        var missingInDark = light.Keys.Where(k => !dark.ContainsKey(k)).OrderBy(k => k).ToList();
        var missingInLight = dark.Keys.Where(k => !light.ContainsKey(k)).OrderBy(k => k).ToList();
        Assert.True(missingInDark.Count == 0, "深色主题缺少画刷：" + string.Join(", ", missingInDark));
        Assert.True(missingInLight.Count == 0, "浅色主题缺少画刷：" + string.Join(", ", missingInLight));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextBrushes_MeetWcagAA_OnTheirSurfaces(bool dark)
    {
        var brushes = LoadEffectiveSolidBrushes(dark);
        var pairs = new List<(string Foreground, string Background)>
        {
            // 正文三级文字
            ("TextPrimary", "Surface"), ("TextPrimary", "SurfaceMuted"), ("TextPrimary", "WindowBackground"),
            ("TextPrimary", "InfoSurface"), ("TextPrimary", "PassSurface"), ("TextPrimary", "FailSurface"),
            ("TextPrimary", "DangerSurface"), ("TextPrimary", "WarningSurface"),
            ("TextSecondary", "Surface"), ("TextSecondary", "SurfaceMuted"), ("TextSecondary", "WindowBackground"),
            ("TextMuted", "Surface"), ("TextMuted", "SurfaceMuted"), ("TextMuted", "WindowBackground"),
            ("TextMuted", "InfoSurface"), ("TextMuted", "PassSurface"), ("TextMuted", "FailSurface"),
            ("TextMuted", "DangerSurface"), ("TextMuted", "WarningSurface"),
            // 读数与输入
            ("ValueText", "Surface"), ("ValueText", "SurfaceMuted"), ("ValueText", "EditableSurface"), ("ValueText", "ElectricSurface"),
            // 判定/状态文字专用色阶
            ("PassText", "Surface"), ("PassText", "PassSurface"), ("PassText", "WindowBackground"),
            ("FailText", "Surface"), ("FailText", "FailSurface"), ("FailText", "WindowBackground"),
            ("InfoDeep", "Surface"), ("InfoDeep", "WindowBackground"), ("InfoDeep", "InfoSurface"), ("InfoDeep", "InfoSurfaceAlt"),
            ("InfoTextAlt", "InfoSurfaceAlt"),
            ("DangerText", "Surface"), ("DangerText", "DangerSurface"),
            ("WarningText", "Surface"), ("WarningText", "WarningSurface"),
            ("WarningStrong", "Surface"), ("WarningStrong", "WindowBackground"), ("WarningStrong", "InfoSurface"), ("WarningStrong", "WarningSurface"),
            ("Required", "Surface"),
            ("AdminAccent", "Surface"), ("AdminAccent", "AdminTint"),
            ("White", "PrimaryButton"), ("White", "PrimaryButtonHover"), ("White", "PrimaryButtonPressed")
        };
        if (dark)
        {
            // 深色主题的反白文字用深墨色，落在亮橙/亮黄告警填充面上
            pairs.Add(("TextOnAccent", "Fail"));
            pairs.Add(("TextOnAccent", "Warning"));
        }
        else
        {
            // 浅色主题的反白文字是纯白，落在深色信息蓝/危险红填充面上
            pairs.Add(("TextOnAccent", "Info"));
            pairs.Add(("TextOnAccent", "Danger"));
        }

        var failures = new List<string>();
        foreach (var (fg, bg) in pairs)
        {
            double ratio = Contrast(Resolve(brushes, fg), Resolve(brushes, bg));
            if (ratio < 4.5)
                failures.Add($"{fg} on {bg} = {ratio:0.00}:1 (< 4.5)");
        }

        Assert.True(failures.Count == 0,
            $"{(dark ? "深色" : "浅色")}主题以下文字对比度不足 WCAG AA 4.5:1：\n  " + string.Join("\n  ", failures));
    }

    [Fact]
    public void PrimaryButton_UsesDedicatedTokens_NotTextAccents()
    {
        // 主按钮底色/悬停/按下必须来自 PrimaryButton* 令牌；InfoDeep/AccentDeep 在深色主题里是亮蓝文字色，
        // 复用到按钮底色会让白字对比度骤降（这正是旧的深色主题悬停态问题）。
        foreach (bool dark in new[] { false, true })
        {
            var brushes = LoadEffectiveSolidBrushes(dark);
            Color normal = brushes["Brush.PrimaryButton"];
            Color hover = brushes["Brush.PrimaryButtonHover"];
            Color pressed = brushes["Brush.PrimaryButtonPressed"];
            Assert.True(Contrast(Colors.White, normal) >= 4.5, $"PrimaryButton 白字对比度不足（dark={dark}）");
            Assert.True(Contrast(Colors.White, hover) >= 4.5, $"PrimaryButtonHover 白字对比度不足（dark={dark}）");
            Assert.True(Contrast(Colors.White, pressed) >= 4.5, $"PrimaryButtonPressed 白字对比度不足（dark={dark}）");
            Assert.NotEqual(hover, normal);
            Assert.NotEqual(pressed, hover);
        }

        string themeXaml = File.ReadAllText(ThemePath("Theme.xaml"));
        Assert.Contains("Value=\"{DynamicResource Brush.PrimaryButton}\"", themeXaml, StringComparison.Ordinal);
        Assert.Contains("Value=\"{DynamicResource Brush.PrimaryButtonHover}\"", themeXaml, StringComparison.Ordinal);
        Assert.Contains("Value=\"{DynamicResource Brush.PrimaryButtonPressed}\"", themeXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuccessSemantic_AliasesPassFamily(bool dark)
    {
        // 「成功/就绪」与「判定合格」同属正向语义：两套主题里色值必须一致，避免同一界面出现两种绿。
        var brushes = LoadEffectiveSolidBrushes(dark);
        Assert.Equal(brushes["Brush.Pass"], brushes["Brush.Success"]);
        Assert.Equal(brushes["Brush.PassSurface"], brushes["Brush.SuccessSurface"]);
        Assert.Equal(brushes["Brush.PassOutline"], brushes["Brush.SuccessOutline"]);
    }

    [Fact]
    public void HandyControlBridge_IsDefinedInBothThemes_AndMatchesSemanticPalette()
    {
        var lightRaw = LoadEffectiveSolidBrushes(false);
        var darkRaw = LoadEffectiveSolidBrushes(true);
        var lightOwn = ParseSolidBrushes(ThemePath("Theme.xaml"));
        var darkOwn = ParseSolidBrushes(ThemePath("Theme.Dark.xaml"));

        // 两套主题都要自己定义桥接画刷（不能只靠继承另一套的值，否则换肤时会残留旧配色）
        (string Bridge, string Token)[] shared =
        {
            ("RegionBrush", "Surface"),
            ("ThirdlyRegionBrush", "Surface"),
            ("BackgroundBrush", "WindowBackground"),
            ("BorderBrush", "Outline"),
            ("SecondaryBorderBrush", "OutlineStrong"),
            ("PrimaryTextBrush", "TextPrimary"),
            ("SecondaryTextBrush", "TextSecondary"),
            ("ThirdlyTextBrush", "TextMuted"),
            ("ReverseTextBrush", "TextOnAccent"),
            ("TitleBrush", "TextPrimary"),
            ("TextIconBrush", "TextOnDark"),
            ("DefaultBrush", "Surface"),
            ("LightPrimaryBrush", "InfoSurface"),
            ("PrimaryBrush", "PrimaryButton"),
            ("DarkPrimaryBrush", "PrimaryButtonHover"),
            ("LightDangerBrush", "DangerSurface"),
            ("DangerBrush", "Danger"),
            ("DarkDangerBrush", "DangerText"),
            ("LightWarningBrush", "WarningSurface"),
            ("WarningBrush", "Warning"),
            ("DarkWarningBrush", "WarningText"),
            ("LightInfoBrush", "InfoSurfaceAlt"),
            ("InfoBrush", "Info"),
            ("DarkInfoBrush", "InfoTextAlt"),
            ("LightSuccessBrush", "SuccessSurface"),
            ("SuccessBrush", "Success"),
            ("DarkSuccessBrush", "PassText"),
            ("AccentBrush", "Fail"),
            ("DarkAccentBrush", "Fail")
        };

        foreach (var (bridge, token) in shared)
        {
            Assert.True(lightOwn.ContainsKey(bridge), $"Theme.xaml 缺少 HandyControl 桥接画刷 {bridge}");
            Assert.True(darkOwn.ContainsKey(bridge), $"Theme.Dark.xaml 缺少 HandyControl 桥接画刷 {bridge}");
            Assert.Equal(lightRaw["Brush." + token], lightRaw[bridge]);
            Assert.Equal(darkRaw["Brush." + token], darkRaw[bridge]);
        }

        // 次级区域 / 默认悬停底色在两套主题里方向相反：浅色往灰走、深色往亮走
        Assert.Equal(lightRaw["Brush.WindowBackground"], lightOwn["SecondaryRegionBrush"]);
        Assert.Equal(lightRaw["Brush.WindowBackground"], lightOwn["DarkDefaultBrush"]);
        Assert.Equal(darkRaw["Brush.SurfaceMuted"], darkOwn["SecondaryRegionBrush"]);
        Assert.Equal(darkRaw["Brush.ControlHover"], darkOwn["DarkDefaultBrush"]);

        // 关键桥接画刷必须随主题变化，否则深色主题下第三方控件仍是浅色
        foreach (string bridge in new[] { "RegionBrush", "SecondaryRegionBrush", "BorderBrush", "PrimaryTextBrush", "PrimaryBrush" })
            Assert.NotEqual(lightRaw[bridge], darkRaw[bridge]);
    }

    private static Color Resolve(Dictionary<string, Color> brushes, string name)
        => name == "White" ? Colors.White : brushes["Brush." + name];

    private static string ThemePath(string fileName)
    {
        Assert.NotNull(TestRepoPaths.RepositoryRoot);
        return Path.Combine(TestRepoPaths.RepositoryRoot!, "src", "OnlineTestSystem.Wpf", "Resources", fileName);
    }

    /// <summary>文件中直接声明的所有 Brush.* 元素（含渐变）→ 元素名。</summary>
    private static Dictionary<string, string> LoadBrushElements(string fileName)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in XDocument.Load(ThemePath(fileName)).Descendants())
        {
            string? key = (string?)e.Attribute(Xaml + "Key");
            if (key is null || !key.StartsWith("Brush.", StringComparison.Ordinal)) continue;
            map[key] = e.Name.LocalName;
        }
        return map;
    }

    private static Dictionary<string, Color> LoadEffectiveSolidBrushes(bool dark)
    {
        var result = ParseSolidBrushes(ThemePath("Theme.xaml"));
        if (dark)
        {
            foreach (var (key, color) in ParseSolidBrushes(ThemePath("Theme.Dark.xaml")))
                result[key] = color;
        }
        return result;
    }

    private static Dictionary<string, Color> ParseSolidBrushes(string path)
    {
        var map = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var e in XDocument.Load(path).Descendants())
        {
            if (e.Name.LocalName != "SolidColorBrush") continue;
            string? key = (string?)e.Attribute(Xaml + "Key");
            string? hex = (string?)e.Attribute("Color");
            if (key is null || hex is null) continue;
            map[key] = ParseColor(hex);
        }
        return map;
    }

    private static Color ParseColor(string hex)
    {
        hex = hex.Trim().TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        uint argb = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05) / (lb + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }
}
