using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// CSV 单元格转义与公式注入防护。现场会把条码、备注、异常信息写进这些列，
/// 导出后在 Excel 里打开——未转义的内容就是可以被执行的公式。
/// </summary>
public class CsvTests
{
    [Fact]
    public void Escape_QuotesCellsWithSeparators()
    {
        Assert.Equal("\"a,b\"", Csv.Escape("a,b"));
        Assert.Equal("\"line1\nline2\"", Csv.Escape("line1\nline2"));
        Assert.Equal("\"carriage\rreturn\"", Csv.Escape("carriage\rreturn"));
        Assert.Equal("\"say \"\"hi\"\"\"", Csv.Escape("say \"hi\""));
    }

    [Fact]
    public void Escape_LeavesPlainTextUntouched()
    {
        Assert.Equal("abc", Csv.Escape("abc"));
        Assert.Equal(string.Empty, Csv.Escape(null));
        Assert.Equal(string.Empty, Csv.Escape(string.Empty));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+SUM(A1)", "'+SUM(A1)")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")]
    public void Escape_NeutralisesFormulaPrefixes(string input, string expected)
        => Assert.Equal(expected, Csv.Escape(input));

    [Theory]
    [InlineData("-12.5")]
    [InlineData("+12.5")]
    [InlineData("-1,234.5")]
    public void Escape_DoesNotTurnNegativeNumbersIntoText(string input)
    {
        // 给负数加 ' 前缀会让整列在 Excel 里变成文本，求和/排序全部失效
        string escaped = Csv.Escape(input);

        Assert.DoesNotContain("'", escaped);
    }

    [Fact]
    public void Escape_CombinesGuardAndQuotingCorrectly()
    {
        // 前缀必须在引号内部，否则写出的不是引用字段，逗号也不会被转义
        Assert.Equal("\"'=1,2\"", Csv.Escape("=1,2"));
    }

    [Fact]
    public void AppendRow_JoinsCellsWithCommas()
    {
        var sb = new System.Text.StringBuilder();
        Csv.AppendRow(sb, "a", "b,c", null);

        Assert.Equal("a,\"b,c\"," + Environment.NewLine, sb.ToString());
    }

    [Fact]
    public void SanitizeSheetName_StripsIllegalCharsAndTruncates()
    {
        Assert.Equal("a_b_c_d_e_f_g_h", ExcelReportExporter.SanitizeSheetName("a[b]c:d*e?f/g\\h"));
        Assert.Equal(31, ExcelReportExporter.SanitizeSheetName(new string('x', 50)).Length);
        Assert.Equal("Report", ExcelReportExporter.SanitizeSheetName("   "));
        Assert.Equal("Report", ExcelReportExporter.SanitizeSheetName(null));
        Assert.Equal("20261210_123456", ExcelReportExporter.SanitizeSheetName("20261210_123456"));
    }

    [Fact]
    public void SanitizeSheetName_DropsLeadingAndTrailingQuotes()
    {
        Assert.Equal("Report", ExcelReportExporter.SanitizeSheetName("'Report'"));
        Assert.Equal("Data", ExcelReportExporter.SanitizeSheetName("'Data'"));
    }
}
