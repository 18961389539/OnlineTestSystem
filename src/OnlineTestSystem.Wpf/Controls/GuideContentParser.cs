using System.Text;
using System.Text.RegularExpressions;

namespace OnlineTestSystem.Wpf.Controls;

internal enum GuideBlockKind
{
    Section,
    Bullet,
    Step,
    Paragraph
}

internal sealed record GuideBlock(GuideBlockKind Kind, string Text);

internal sealed record GuideSection(string Heading, IReadOnlyList<GuideBlock> Blocks)
{
    public string SearchText { get; } = string.Join(" ", Blocks.Select(b => b.Text).Prepend(Heading));
}

/// <summary>
/// 页面说明与用户手册共用的正文解析器（唯一正文源：Help*Body 资源）。
/// 正文用 "•"（U+2022）分隔节标题、条目与段落——XAML 资源加载时会把字符串里的
/// 换行归一成空格，所以不能靠换行分条；这里同时兼容代码里直接传入的换行文本。
/// 约定：
///   【N】开头 → 节标题；
///   · 开头     → 条目（渲染成圆点列表项）；
///   数字编号   → 步骤（加粗前缀）；
///   其余       → 普通段落。
/// </summary>
internal static class GuideContentParser
{
    private static readonly Regex SectionHeader = new(@"^【\d+】", RegexOptions.Compiled);
    private static readonly Regex NumberedLine = new(@"^\d+[）)]", RegexOptions.Compiled);

    public static IReadOnlyList<GuideBlock> Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<GuideBlock>();

        var parts = body.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', '•')
            .Split('•', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var blocks = new List<GuideBlock>(parts.Length);
        foreach (var part in parts)
        {
            if (SectionHeader.IsMatch(part))
            {
                blocks.Add(new GuideBlock(GuideBlockKind.Section, part));
            }
            else if (part.StartsWith('·') || part.StartsWith('•'))
            {
                blocks.Add(new GuideBlock(GuideBlockKind.Bullet, part[1..].Trim()));
            }
            else if (NumberedLine.IsMatch(part))
            {
                blocks.Add(new GuideBlock(GuideBlockKind.Step, part));
            }
            else
            {
                blocks.Add(new GuideBlock(GuideBlockKind.Paragraph, part));
            }
        }
        return blocks;
    }

    /// <summary>按节分组，供手册窗口生成目录、搜索索引与正文。</summary>
    public static IReadOnlyList<GuideSection> ParseSections(string? body)
    {
        var sections = new List<GuideSection>();
        List<GuideBlock>? blocks = null;
        string heading = string.Empty;

        foreach (var block in Parse(body))
        {
            if (block.Kind == GuideBlockKind.Section)
            {
                if (blocks != null) sections.Add(new GuideSection(heading, blocks));
                heading = block.Text;
                blocks = new List<GuideBlock>();
            }
            else
            {
                if (blocks == null)
                {
                    blocks = new List<GuideBlock>();
                    heading = string.Empty;
                }
                blocks.Add(block);
            }
        }

        if (blocks != null) sections.Add(new GuideSection(heading, blocks));
        return sections;
    }

    public static int StepPrefixLength(string text)
    {
        int end = text.IndexOfAny(new[] { '）', ')' });
        return end >= 0 ? end + 1 : 0;
    }

    /// <summary>去掉节标题的「【N】」编号，供节跳转按钮使用。</summary>
    public static string SectionLabel(string heading)
        => SectionHeader.Replace(heading, string.Empty, 1).Trim();

    /// <summary>给手册搜索框使用的无分隔符文本。</summary>
    public static string ToSearchText(string? body)
        => string.Join(" ", Parse(body).Select(b => b.Text));

    /// <summary>给 PDF 导出使用的多行纯文本（QuestPDF 保留 \n 换行）。</summary>
    public static string ToPlainText(string? body)
    {
        var builder = new StringBuilder();
        foreach (var block in Parse(body))
        {
            if (block.Kind == GuideBlockKind.Section)
            {
                if (builder.Length > 0) builder.Append("\n\n");
                builder.Append(block.Text);
                continue;
            }

            if (builder.Length > 0) builder.Append('\n');
            if (block.Kind == GuideBlockKind.Bullet) builder.Append("• ");
            builder.Append(block.Text);
        }
        return builder.ToString();
    }
}
