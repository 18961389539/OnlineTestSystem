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
        sheet1.Name = Path.GetFileNameWithoutExtension(outputPath);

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
            sheet2.Name = rawSheetName;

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
            }
        }

        workbook.Save();
        return outputPath;
    }
}
