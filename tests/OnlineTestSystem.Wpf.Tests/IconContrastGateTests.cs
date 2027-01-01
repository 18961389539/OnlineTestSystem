using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 浅色底上的白图标门禁。
/// <para>
/// 项目里的次要按钮（DialogButton / DialogDangerButton）是浅灰底，只有主色按钮（DialogPrimaryButton）才是蓝底白字。
/// 图标如果写死白色又放在次要按钮里，屏幕上就只剩一个空按钮——设备运维页的「刷新」出过这个回归。
/// 这条静态检查要求：白色图标只能出现在主色按钮里，其余按钮一律用 Brush.TextPrimary / Brush.TextSecondary。
/// </para>
/// </summary>
public class IconContrastGateTests
{
    private const string PrimaryButtonStyle = "DialogPrimaryButton";

    [Fact]
    public void WhiteIcons_OnlyInsidePrimaryButtons()
    {
        var files = TestRepoPaths.XamlFiles();
        Assert.NotEmpty(files); // 找不到仓库根时直接失败，别让门禁静默跳过

        var offenders = new List<string>();
        int whiteIconCount = 0;

        foreach (string path in files)
        {
            var doc = XDocument.Load(path, LoadOptions.SetLineInfo);
            string fileName = Path.GetFileName(path);

            foreach (var button in doc.Descendants().Where(e => e.Name.LocalName is "Button" or "ToggleButton"))
            {
                string? style = (string?)button.Attribute("Style");
                bool isPrimary = style != null
                    && style.Contains(PrimaryButtonStyle, StringComparison.Ordinal);

                foreach (var icon in button.Descendants().Where(e => e.Name.LocalName is "Path" or "TextBlock"))
                {
                    if (!UsesWhiteBrush(icon)) continue;
                    whiteIconCount++;
                    if (isPrimary) continue;

                    int line = ((IXmlLineInfo)button).LineNumber;
                    string label = (string?)button.Attribute("Content")
                        ?? (string?)button.Attribute("x:Name")
                        ?? (string?)button.Attribute("Name")
                        ?? "(无文案)";
                    offenders.Add($"{fileName}:{line} :: 按钮「{label}」样式为 {style ?? "(默认)"}，内部却用了白色图标/文字");
                }
            }
        }

        Assert.True(whiteIconCount > 0, "没有扫描到任何白色图标，说明扫描逻辑失效了。");
        Assert.True(offenders.Count == 0,
            "白色图标只能放在主色按钮（DialogPrimaryButton）里，否则在浅灰底上不可见；其余按钮请用 Brush.TextPrimary：" +
            "\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>直接写死白色，或在 Style 触发器/Setter 里写死白色（禁用态变灰是允许的）。</summary>
    private static bool UsesWhiteBrush(XElement element)
    {
        if (IsWhite((string?)element.Attribute("Fill"))) return true;
        if (IsWhite((string?)element.Attribute("Foreground"))) return true;

        foreach (var setter in element.Descendants().Where(e => e.Name.LocalName == "Setter"))
        {
            string? property = (string?)setter.Attribute("Property");
            if (property is not ("Fill" or "Foreground")) continue;
            if (IsWhite((string?)setter.Attribute("Value"))) return true;
        }
        return false;
    }

    private static bool IsWhite(string? value)
        => value is not null && value.Trim().ToUpperInvariant()
            is "WHITE" or "#FFF" or "#FFFF" or "#FFFFFF" or "#FFFFFFFF";
}
