namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 把 Excel 剪贴板文本解析成二维文本矩阵。
/// 只做分隔，不做数值判断——非法值由 ViewModel 逐格跳过并计数，
/// 这样「表头行」「空列」这类常见情况不会整块粘贴失败。
/// </summary>
public static class RecipeGridPasteParser
{
    public static IReadOnlyList<IReadOnlyList<string>> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<IReadOnlyList<string>>();

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();

        // Excel 复制整行时末尾常带一个空行，丢掉它，避免多算一行“跳过”。
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1])) lines.RemoveAt(lines.Count - 1);

        return lines
            .Select(line => (IReadOnlyList<string>)line.Split('\t'))
            .ToList();
    }
}
