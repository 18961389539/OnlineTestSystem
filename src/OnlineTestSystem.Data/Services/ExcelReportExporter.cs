using System.Globalization;
using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 测试记录 Excel 导出。
/// · 国标 / 欧标（公制）：使用 IEC.xlsx 模板，Sheet1 汇总 + Sheet2 原始记录；
/// · 美标（ASTM F558）：使用 ASTM.xlsx 模板，风量 CFM、真空度 inH₂O、空气瓦特 AW；
/// · 混合标准导出：以 IEC 工作簿为主，把 ASTM 模板的两张表复制进来分别写入美标记录，
///   保证同一份导出文件内公制/美标数据不混列、不换算。
/// 脱离本地 Office COM 依赖且无 5000 条限制。
/// </summary>
public sealed class ExcelReportExporter
{
    public const string IecTemplateFileName = "IEC.xlsx";
    public const string AstmTemplateFileName = "ASTM.xlsx";
    public const string AstmSummarySheetName = "ASTM F558";

    /// <summary>
    /// 按记录冻结的标准自动选择模板并导出。返回实际输出文件路径。
    /// <paramref name="reportDirectory"/> 为存放 IEC.xlsx / ASTM.xlsx 模板的目录。
    /// </summary>
    public string ExportRecordsRouted(
        IReadOnlyList<TestRecord> records,
        string reportDirectory,
        string outputPath,
        string rawSheetName,
        string astmRawSheetName = "ASTM Raw Records")
    {
        if (records.Count == 0)
            throw new ArgumentException("No records to export.", nameof(records));

        var usRecords = new List<TestRecord>();
        var metricRecords = new List<TestRecord>();
        foreach (var record in records)
        {
            if (ResolveStandard(record) == TestStandard.US) usRecords.Add(record);
            else metricRecords.Add(record);
        }

        if (usRecords.Count == 0)
        {
            return ExportRecords(
                metricRecords,
                Path.Combine(reportDirectory, IecTemplateFileName),
                outputPath,
                rawSheetName);
        }

        if (metricRecords.Count == 0)
        {
            return ExportRecords(
                usRecords,
                Path.Combine(reportDirectory, AstmTemplateFileName),
                outputPath,
                astmRawSheetName,
                TestStandard.US);
        }

        return ExportMixedRecords(
            metricRecords, usRecords, reportDirectory, outputPath, rawSheetName, astmRawSheetName);
    }

    /// <summary>记录实际适用的标准：优先取冻结快照，老记录回退到记录列（默认 CN）。</summary>
    public static TestStandard ResolveStandard(TestRecord record)
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        return TestStandardCatalog.Parse(snapshot?.Standard ?? record.Standard);
    }

    /// <summary>
    /// 使用指定模板填充记录。默认按 IEC 公制布局；<paramref name="standard"/> 为 US 时按 ASTM 布局。
    /// </summary>
    public string ExportRecords(
        IReadOnlyList<TestRecord> records,
        string templatePath,
        string outputPath,
        string rawSheetName,
        TestStandard standard = TestStandard.CN)
    {
        if (!File.Exists(templatePath))
            throw new FileNotFoundException("Excel report template not found.", templatePath);

        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        File.Copy(templatePath, outputPath, overwrite: true);

        using var workbook = new XLWorkbook(outputPath);
        if (standard == TestStandard.US)
        {
            FillAstmSheets(
                workbook.Worksheet(1),
                workbook.Worksheets.Count >= 2 ? workbook.Worksheet(2) : null,
                records,
                rawSheetName);
        }
        else
        {
            FillIecSheets(workbook, records, outputPath, rawSheetName);
        }

        workbook.Save();
        return outputPath;
    }

    /// <summary>混合标准：IEC 模板作为主工作簿，复制 ASTM 两张表写入美标记录。</summary>
    private static string ExportMixedRecords(
        IReadOnlyList<TestRecord> metricRecords,
        IReadOnlyList<TestRecord> usRecords,
        string reportDirectory,
        string outputPath,
        string rawSheetName,
        string astmRawSheetName)
    {
        string iecTemplate = Path.Combine(reportDirectory, IecTemplateFileName);
        string astmTemplate = Path.Combine(reportDirectory, AstmTemplateFileName);
        if (!File.Exists(iecTemplate))
            throw new FileNotFoundException("Excel report template not found.", iecTemplate);
        if (!File.Exists(astmTemplate))
            throw new FileNotFoundException("Excel report template not found.", astmTemplate);

        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        File.Copy(iecTemplate, outputPath, overwrite: true);

        using var workbook = new XLWorkbook(outputPath);
        FillIecSheets(workbook, metricRecords, outputPath, rawSheetName);

        using var astmSource = new XLWorkbook(astmTemplate);
        string summaryName = UniqueSheetName(workbook, AstmSummarySheetName);
        string rawName = UniqueSheetName(workbook, SanitizeSheetName(astmRawSheetName));
        astmSource.Worksheet(1).CopyTo(workbook, summaryName);
        astmSource.Worksheet(2).CopyTo(workbook, rawName);

        FillAstmSheets(workbook.Worksheet(summaryName), workbook.Worksheet(rawName), usRecords, rawName);
        workbook.Save();
        return outputPath;
    }

    // ── IEC / 公制布局 ──────────────────────────────────────────────────

    private static void FillIecSheets(
        XLWorkbook workbook,
        IReadOnlyList<TestRecord> records,
        string outputPath,
        string rawSheetName)
    {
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
                    "Closed Inlet Power(W)", "Closed Efficiency(%)",
                    "Standard", "Air Watts(AW)"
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
                sheet2.Cell(row, 25).Value = r.Standard;
                SetOrBlank(sheet2, row, 26, r.ExportAirWatts);
            }
        }
    }

    // ── ASTM F558 / 美标布局 ────────────────────────────────────────────

    private static void FillAstmSheets(
        IXLWorksheet summary,
        IXLWorksheet? raw,
        IReadOnlyList<TestRecord> records,
        string rawSheetName)
    {
        if (summary.IsProtected) summary.Unprotect();
        // 汇总页名称由模板（ASTM F558）或混合导出时的唯一命名决定，这里不再重命名，避免覆盖调用方指定的唯一名

        if (raw != null)
        {
            if (raw.IsProtected) raw.Unprotect();
            raw.Name = DistinctSheetName(SanitizeSheetName(rawSheetName), summary.Name);
        }

        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            int row = 3 + i;

            // 汇总页：Air Flow(CFM) / Suction Power(W) / Efficiency(%) / Max Vacuum(inH2O) / Air Watts(AW)
            summary.Cell(row, 1).Value = r.RecId;
            summary.Cell(row, 2).Value = r.Sn;
            summary.Cell(row, 3).Value = r.ModelName;
            summary.Cell(row, 4).Value = r.LineNum;
            summary.Cell(row, 5).Value = r.TestOpenPower;
            summary.Cell(row, 6).Value = r.TestOpenCurrent;
            summary.Cell(row, 7).Value = r.TestQ;
            summary.Cell(row, 8).Value = r.ExportP > 0 ? r.ExportP : r.TestP2;
            summary.Cell(row, 9).Value = ExportEfficiency(r);
            summary.Cell(row, 10).Value = r.TestVacuum;
            SetOrBlank(summary, row, 11, r.ExportAirWatts);
            summary.Cell(row, 12).Value = TestStandardCatalog.CodeOf(ResolveStandard(r));
            summary.Cell(row, 13).Value = r.TestValue;
            summary.Cell(row, 14).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");

            if (raw == null) continue;

            // 原始记录页：与 IEC 同结构，但风量 CFM / 真空度 inH2O，并追加 Air Watts 与 Standard
            raw.Cell(row, 1).Value = r.RecId;
            raw.Cell(row, 2).Value = r.Sn;
            raw.Cell(row, 3).Value = r.ModelName;
            raw.Cell(row, 4).Value = r.LineNum;
            raw.Cell(row, 5).Value = r.TestOpenPower;
            raw.Cell(row, 6).Value = r.TestOpenCurrent;
            raw.Cell(row, 7).Value = r.TestQ;
            raw.Cell(row, 8).Value = r.ExportP > 0 ? r.ExportP : r.TestP2;
            raw.Cell(row, 9).Value = ExportEfficiency(r);
            raw.Cell(row, 10).Value = r.TestCur1;
            raw.Cell(row, 11).Value = r.TestPow1;
            raw.Cell(row, 12).Value = r.TestQ1;
            raw.Cell(row, 13).Value = r.TestVacuum1;
            raw.Cell(row, 14).Value = r.TestVacuum;
            raw.Cell(row, 15).Value = r.TestValue;
            raw.Cell(row, 16).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
            SetOrBlank(raw, row, 17, r.TestOpenVac);
            SetOrBlank(raw, row, 18, r.TestOpenP2);
            SetOrBlank(raw, row, 19, r.TestOpenEta);
            SetOrBlank(raw, row, 20, r.TestVacPower);
            SetOrBlank(raw, row, 21, r.TestVacCurrent);
            SetOrBlank(raw, row, 22, r.TestVacQ);
            SetOrBlank(raw, row, 23, r.TestVacP2);
            SetOrBlank(raw, row, 24, r.TestVacEta);
            SetOrBlank(raw, row, 25, r.ExportAirWatts);
            raw.Cell(row, 26).Value = TestStandardCatalog.CodeOf(ResolveStandard(r));
        }
    }

    private static double ExportEfficiency(TestRecord record)
    {
        double eta = ParseOrZero(record.ExportEta);
        return eta > 0 ? eta : record.TestEta;
    }

    private static double ParseOrZero(string? text)
        => double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out double value) ? value : 0;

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

    /// <summary>在已有工作簿中取一个不重名的合法 Sheet 名。</summary>
    private static string UniqueSheetName(XLWorkbook workbook, string baseName)
    {
        string candidate = SanitizeSheetName(baseName);
        if (!workbook.Worksheets.Any(w => string.Equals(w.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            return candidate;

        for (int i = 2; ; i++)
        {
            string suffix = $" ({i})";
            string trimmed = candidate.Length + suffix.Length > MaxSheetNameLength
                ? candidate[..(MaxSheetNameLength - suffix.Length)]
                : candidate;
            string name = trimmed + suffix;
            if (!workbook.Worksheets.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
    }
}
