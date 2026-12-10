using System.Globalization;
using System.Text;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// CSV 单元格格式化：转义 + 防电子表格公式注入。
///
/// 三个导出点（审计、设备事件、诊断包）以前各写一份 <c>Escape</c>，都漏了 <c>\r</c>，
/// 也没防公式注入——现场操作员把 <c>==cmd|' /C calc'!A0</c> 之类的内容写进备注，
/// 导出的 CSV 在 Excel 里打开就会当成公式执行。重复实现还意味着修一处漏两处。
/// </summary>
public static class Csv
{
    /// <summary>会让 Excel/WPS 当成公式起始的字符。</summary>
    private static readonly char[] FormulaPrefixes = { '=', '+', '-', '@', '\t', '\r' };

    public static string Escape(string? value)
    {
        string text = value ?? string.Empty;

        // 先加文本前缀再决定要不要引号：反过来会写出 '"xxx' 这种既不是引用字段、
        // 也没转义逗号的畸形单元格。
        if (NeedsFormulaGuard(text)) text = "'" + text;

        bool needsQuotes = text.Contains(',') || text.Contains('"')
                           || text.Contains('\n') || text.Contains('\r');
        if (!needsQuotes) return text;

        return '"' + text.Replace("\"", "\"\"") + '"';
    }

    public static void AppendRow(StringBuilder builder, params string?[] cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(Escape(cells[i]));
        }
        builder.AppendLine();
    }

    /// <summary>整行值拼成 CSV 文本（含行尾换行）。</summary>
    public static string Row(params string?[] cells)
    {
        var sb = new StringBuilder();
        AppendRow(sb, cells);
        return sb.ToString();
    }

    /// <summary>
    /// 负数也是以 <c>-</c> 开头的，直接给所有 <c>-</c> 开头的值加前缀会把「-12.5」变成文本，
    /// 下游按列求和、排序全部失效。所以先看它是不是一个合法数字。
    /// </summary>
    private static bool NeedsFormulaGuard(string text)
    {
        if (text.Length == 0) return false;
        if (Array.IndexOf(FormulaPrefixes, text[0]) < 0) return false;

        return !double.TryParse(
            text,
            NumberStyles.Float | NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture,
            out _);
    }
}
