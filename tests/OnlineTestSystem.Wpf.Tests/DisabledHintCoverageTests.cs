using System.IO;
using System.Xml.Linq;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 禁用态提示覆盖率门禁。
/// <para>
/// 规则：**凡是可能变灰的按钮，都必须说明为什么灰、怎么解锁**。
/// "可能变灰"的判定依据是 XAML 上的 <c>IsEnabled</c> —— 自身或其祖先容器绑定了
/// <c>IsEnabled</c>（或写死 <c>False</c>）。项目里几乎不用 <c>RelayCommand(CanExecute)</c>
/// （全仓仅 1 处），所以屏幕上变灰的按钮基本都能被这条规则覆盖。
/// </para>
/// <para>
/// 为什么用静态检查而不是跑起来遍历视觉树：运行时要知道每个页面的 VM 状态，
/// 而"某个状态下的某个按钮"要逐页造夹具，容易变成一堆只验证了快乐路径的假绿。
/// 静态检查的好处是<b>新增按钮忘了写提示会立刻失败</b>，这正是要守住的东西。
/// </para>
/// <para>
/// 已知盲区（写在这里，避免后人误以为全覆盖）：通过 <c>Style</c> 里的
/// <c>Setter Property="IsEnabled"</c> 或 C# 代码赋值变灰的按钮不在检查范围内。
/// </para>
/// </summary>
public class DisabledHintCoverageTests
{
    /// <summary>
    /// 白名单：确实不需要提示的按钮。每条都必须能对上实际元素，否则视为过期条目直接失败。
    /// 控制在 8 条以内——白名单变长说明规则在失效，而不是规则太严。
    /// </summary>
    private static readonly (string File, string Hint, string Reason)[] Exemptions =
    {
        ("UsersAuditPageView.xaml", "BtnCancel",
            "新增账号表单只有在有管理权限时才能打开，祖先的 CanManageUsers 约束不会真正禁用；" +
            "且『取消』语义自解释，加提示反而制造噪音。")
    };

    [Fact]
    public void EveryButtonThatCanGoGrey_ExplainsWhy()
    {
        var files = TestRepoPaths.XamlFiles();
        Assert.NotEmpty(files); // 找不到仓库根时这里会失败，别让门禁静默跳过

        var offenders = new List<string>();
        var usedExemptions = new HashSet<int>();
        int guardedCount = 0;

        foreach (string path in files)
        {
            var doc = ParseOrFail(path);
            string fileName = Path.GetFileName(path);

            foreach (var button in doc.Descendants().Where(IsButton))
            {
                if (!CanGoGrey(button)) continue;
                guardedCount++;
                if (HasTooltip(button)) continue;

                int exemptIndex = FindExemption(fileName, button);
                if (exemptIndex >= 0)
                {
                    usedExemptions.Add(exemptIndex);
                    continue;
                }

                offenders.Add($"{fileName} :: {Describe(button)}");
            }
        }

        for (int i = 0; i < Exemptions.Length; i++)
        {
            Assert.True(usedExemptions.Contains(i),
                $"白名单条目已过期（找不到对应按钮），请删除：{Exemptions[i].File} :: {Exemptions[i].Hint}");
        }

        Assert.True(guardedCount > 0, "没有扫描到任何受 IsEnabled 约束的按钮，说明解析逻辑失效了。");
        Assert.True(offenders.Count == 0,
            "以下按钮会变灰但没说明原因，请补 controls:ToolTipAssistant.Title/Detail" +
            "（标题用按钮名，详情写「为什么不可用 + 怎么解锁」）：\n  "
            + string.Join("\n  ", offenders));
        Assert.True(Exemptions.Length <= 8,
            $"白名单已有 {Exemptions.Length} 条，超过 8 条说明该补提示而不是继续豁免。");
    }

    [Fact]
    public void EveryXamlParses()
    {
        // 解析失败会让上面的门禁漏扫整份文件，"漏扫"比"报错"危险得多，所以单独守一条。
        foreach (string path in TestRepoPaths.XamlFiles())
            ParseOrFail(path);
    }

    private static XDocument ParseOrFail(string path)
    {
        try
        {
            return XDocument.Load(path, LoadOptions.SetLineInfo);
        }
        catch (Exception ex)
        {
            Assert.Fail($"无法解析 {Path.GetFileName(path)}：{ex.Message}");
            throw; // 不可达，仅为满足编译器
        }
    }

    private static bool IsButton(XElement element)
        => element.Name.LocalName == "Button";

    /// <summary>自身或任一祖先绑定了 IsEnabled，或写死为 False。</summary>
    private static bool CanGoGrey(XElement button)
        => button.AncestorsAndSelf().Any(HasEnabledConstraint);

    private static bool HasEnabledConstraint(XElement element)
    {
        var attr = Attribute(element, "IsEnabled");
        if (attr is null) return false;
        string value = attr.Value.Trim();
        return value.Contains("Binding", StringComparison.Ordinal)
               || string.Equals(value, "False", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasTooltip(XElement button)
    {
        foreach (string name in new[] { "ToolTip", "ToolTipAssistant.Title" })
        {
            var attr = Attribute(button, name);
            if (attr is not null && !string.IsNullOrWhiteSpace(attr.Value)) return true;
        }
        return false;
    }

    /// <summary>
    /// 按本地名找属性：附加属性在 XAML 里带前缀（<c>controls:ToolTipAssistant.Title</c>），
    /// 而 <c>IsEnabled</c> 无前缀，所以要按 LocalName 匹配、忽略命名空间。
    /// </summary>
    private static XAttribute? Attribute(XElement element, string localName)
        => element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName);

    private static int FindExemption(string fileName, XElement button)
    {
        string text = Describe(button);
        for (int i = 0; i < Exemptions.Length; i++)
        {
            var (file, hint, _) = Exemptions[i];
            if (string.Equals(file, fileName, StringComparison.Ordinal)
                && text.Contains(hint, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>报错信息里给出人能定位到元素的东西：x:Name 优先，其次按钮文字，最后是行号。</summary>
    private static string Describe(XElement element)
    {
        var name = Attribute(element, "Name");
        if (name is not null && !string.IsNullOrWhiteSpace(name.Value)) return name.Value;

        var content = Attribute(element, "Content");
        string label = content is null ? "(内容由模板生成)" : content.Value;
        var line = (element as System.Xml.IXmlLineInfo)?.LineNumber ?? 0;
        return $"{label} @line {line}";
    }
}
