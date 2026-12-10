using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

public sealed class ExcelReportExporter
{
    /// <summary>
    /// 使用原版 IEC.xlsx 模板填充 Sheet1（汇总）与 Sheet2（原始记录），脱离本地 Office COM 依赖且无 5000 条限制。
    /// Sheet2 名称由界面按当前语言传入，数据层不依赖本地化资源。
    /// </summary>
    public string ExportRecords(IReadOnlyList<TestRecord> records, string templatePath, string outputPath, string rawSheetName)
    {
        if (!File.Exists(templatePath))
            throw new FileNotFoundException("Excel report template not found.", templatePath);

        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        File.Copy(templatePath, outputPath, overwrite: true);

        using var workbook = new XLWorkbook(outputPath);
        var sheet1 = workbook.Worksheet(1);
        if (sheet1.IsProtected) sheet1.Unprotect();

        // Sheet 名不能直接用文件名：Excel 限制 31 字符、且不允许 [ ] : * ? / \
        // （文件名允许的字符集比 Sheet 名宽）。超限时 ClosedXML 会抛异常，
        // 而这时模板已经复制成输出文件，用户会得到一个打不开的残留 xlsx + 一个报错。
        sheet1.Name = SanitizeSheetName(Path.GetFileNameWithoutExtension(outputPath));

        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            int row = 3 + i;
            sheet1.Cell(row, 1).Value = r.RecId;
            sheet1.Cell(row, 2).Value = r.Sn;
            sheet1.Cell(row, 3).Value = r.ModelName;
            sheet1.Cell(row, 4).Value = r.LineNum;
            sheet1.Cell(row, 5).Value = r.TestOpenPower;
            sheet1.Cell(row, 6).Value = r.TestOpenCurrent;
            sheet1.Cell(row, 7).Value = $"{r.TestQ}{r.Unit}";
            sheet1.Cell(row, 8).Value = r.TestP2;
            sheet1.Cell(row, 9).Value = r.TestEta;
            sheet1.Cell(row, 10).Value = r.TestVacuum;
            sheet1.Cell(row, 11).Value = r.TestValue;
            sheet1.Cell(row, 12).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
        }

        if (workbook.Worksheets.Count >= 2)
        {
            var sheet2 = workbook.Worksheet(2);
            if (sheet2.IsProtected) sheet2.Unprotect();
            sheet2.Name = DistinctSheetName(SanitizeSheetName(rawSheetName), sheet1.Name);

            // v3.3：全开/全闭阶段的派生量追加在原始记录页尾部。
            // 模板里没有这几列，表头在写数据前补一次（幂等：Q2 已有值就跳过）。
            if (string.IsNullOrWhiteSpace(sheet2.Cell(2, 17).GetString()))
            {
                string[] extraHeaders =
                {
                    "Open Vacuum(kPa)", "Open Inlet Power(W)", "Open Efficiency(%)",
                    "Closed Power(W)", "Closed Current(A)", "Closed Volume",
                    "Closed Inlet Power(W)", "Closed Efficiency(%)"
                };
                for (int c = 0; c < extraHeaders.Length; c++)
                {
                    sheet2.Cell(2, 17 + c).Value = extraHeaders[c];
                    sheet2.Cell(2, 17 + c).Style = sheet2.Cell(2, 16).Style;
                }
            }

            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                int row = 3 + i;
                sheet2.Cell(row, 1).Value = r.RecId;
                sheet2.Cell(row, 2).Value = r.Sn;
                sheet2.Cell(row, 3).Value = r.ModelName;
                sheet2.Cell(row, 4).Value = r.LineNum;
                sheet2.Cell(row, 5).Value = r.TestOpenPower;
                sheet2.Cell(row, 6).Value = r.TestOpenCurrent;
                sheet2.Cell(row, 7).Value = $"{r.TestQ}{r.Unit}";
                sheet2.Cell(row, 8).Value = r.TestP2;
                sheet2.Cell(row, 9).Value = r.TestEta;
                sheet2.Cell(row, 10).Value = r.TestCur1;
                sheet2.Cell(row, 11).Value = r.TestPow1;
                sheet2.Cell(row, 12).Value = $"{r.TestQ1}{r.Unit}";
                sheet2.Cell(row, 13).Value = r.TestVacuum1;
                sheet2.Cell(row, 14).Value = r.TestVacuum;
                sheet2.Cell(row, 15).Value = r.TestValue;
                sheet2.Cell(row, 16).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
                // 0 表示该记录没有这一项（老记录或当时未启用），留空更诚实
                SetOrBlank(sheet2, row, 17, r.TestOpenVac);
                SetOrBlank(sheet2, row, 18, r.TestOpenP2);
                SetOrBlank(sheet2, row, 19, r.TestOpenEta);
                SetOrBlank(sheet2, row, 20, r.TestVacPower);
                SetOrBlank(sheet2, row, 21, r.TestVacCurrent);
                SetOrBlank(sheet2, row, 22, r.TestVacQ);
                SetOrBlank(sheet2, row, 23, r.TestVacP2);
                SetOrBlank(sheet2, row, 24, r.TestVacEta);
            }
        }

        workbook.Save();
        return outputPath;
    }

    private static void SetOrBlank(IXLWorksheet sheet, int row, int column, double value)
    {
        if (value == 0) return;
        sheet.Cell(row, column).Value = value;
    }

    /// <summary>Excel Sheet 名上限。</summary>
    private const int MaxSheetNameLength = 31;

    /// <summary>
    /// 把任意字符串变成合法的 Sheet 名：替换 Excel 禁止的 7 个字符、
    /// 去掉首尾单引号、截断到 31 字符，空串回落成 "Report"。
    /// </summary>
    public static string SanitizeSheetName(string? raw)
    {
        const string Illegal = "[]:*?/\\";
        var sb = new System.Text.StringBuilder(MaxSheetNameLength);

        foreach (char c in raw ?? string.Empty)
        {
            if (sb.Length >= MaxSheetNameLength) break;
            sb.Append(Illegal.IndexOf(c) >= 0 ? '_' : c);
        }

        // Excel 不允许 Sheet 名以单引号开头或结尾（会与引用语法冲突）
        string name = sb.ToString().Trim().Trim('\'').Trim();
        return name.Length == 0 ? "Report" : name;
    }

    /// <summary>第二个 Sheet 不能与第一个同名（Excel 会拒绝整份工作簿）。</summary>
    private static string DistinctSheetName(string name, string existing)
    {
        if (!string.Equals(name, existing, StringComparison.OrdinalIgnoreCase)) return name;

        const string Suffix = " (2)";
        string trimmed = name.Length + Suffix.Length > MaxSheetNameLength
            ? name[..(MaxSheetNameLength - Suffix.Length)]
            : name;
        return trimmed + Suffix;
    }
}
