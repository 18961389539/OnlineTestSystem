using System.Globalization;
using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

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

    /// <summary>记录实际适用的标准：取自记录冻结的规格快照。</summary>
    public static TestStandard ResolveStandard(TestRecord record)
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        return TestStandardCatalog.Parse(snapshot?.Standard);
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

        var builder = new TestReportDataBuilder();
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var m = builder.BuildMeasurements(r);
            int row = 3 + i;
            sheet1.Cell(row, 1).Value = r.RecId;
            sheet1.Cell(row, 2).Value = r.Sn;
            sheet1.Cell(row, 3).Value = r.ModelName;
            sheet1.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(sheet1, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(sheet1, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurementWithUnit(sheet1, row, 7, Measurement(m, "Q"), "0.###");
            WriteMeasurement(sheet1, row, 8, Measurement(m, "TestP2"));
            WriteMeasurement(sheet1, row, 9, Measurement(m, "TestEta"));
            WriteMeasurement(sheet1, row, 10, Measurement(m, "Vacuum"));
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
                var m = builder.BuildMeasurements(r);
                int row = 3 + i;
                sheet2.Cell(row, 1).Value = r.RecId;
                sheet2.Cell(row, 2).Value = r.Sn;
                sheet2.Cell(row, 3).Value = r.ModelName;
                sheet2.Cell(row, 4).Value = r.LineNum;
                WriteMeasurement(sheet2, row, 5, Measurement(m, "OpenPower"));
                WriteMeasurement(sheet2, row, 6, Measurement(m, "OpenCurrent"));
                WriteMeasurementWithUnit(sheet2, row, 7, Measurement(m, "Q"), "0.###");
                WriteMeasurement(sheet2, row, 8, Measurement(m, "TestP2"));
                WriteMeasurement(sheet2, row, 9, Measurement(m, "TestEta"));
                WriteMeasurement(sheet2, row, 10, Measurement(m, "Eta1Current"));
                WriteMeasurement(sheet2, row, 11, Measurement(m, "Eta1Power"));
                WriteMeasurementWithUnit(sheet2, row, 12, Measurement(m, "Eta1Flow"), "0.###");
                WriteMeasurement(sheet2, row, 13, Measurement(m, "Eta1Vacuum"));
                WriteMeasurement(sheet2, row, 14, Measurement(m, "Vacuum"));
                sheet2.Cell(row, 15).Value = r.TestValue;
                sheet2.Cell(row, 16).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
                WriteMeasurement(sheet2, row, 17, Measurement(m, "OpenVacuum"));
                WriteMeasurement(sheet2, row, 18, Measurement(m, "OpenP2"));
                WriteMeasurement(sheet2, row, 19, Measurement(m, "OpenEta"));
                WriteMeasurement(sheet2, row, 20, Measurement(m, "VacPower"));
                WriteMeasurement(sheet2, row, 21, Measurement(m, "VacCurrent"));
                WriteMeasurement(sheet2, row, 22, Measurement(m, "VacQ"));
                WriteMeasurement(sheet2, row, 23, Measurement(m, "VacP2"));
                WriteMeasurement(sheet2, row, 24, Measurement(m, "VacEta"));
                sheet2.Cell(row, 25).Value = r.Standard;
                WriteMeasurement(sheet2, row, 26, Measurement(m, "AirWatts"));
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

        var builder = new TestReportDataBuilder();
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var m = builder.BuildMeasurements(r);
            int row = 3 + i;
            var exportPower = ResolveExportPower(m);

            // 汇总页：Air Flow(CFM) / Suction Power(W) / Efficiency(%) / Max Vacuum(inH2O) / Air Watts(AW)
            summary.Cell(row, 1).Value = r.RecId;
            summary.Cell(row, 2).Value = r.Sn;
            summary.Cell(row, 3).Value = r.ModelName;
            summary.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(summary, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(summary, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurement(summary, row, 7, Measurement(m, "Q"));
            WriteMeasurement(summary, row, 8, exportPower);
            WriteMeasurement(summary, row, 9, Measurement(m, "Eta"));
            WriteMeasurement(summary, row, 10, Measurement(m, "Vacuum"));
            WriteMeasurement(summary, row, 11, Measurement(m, "AirWatts"));
            summary.Cell(row, 12).Value = TestStandardCatalog.CodeOf(ResolveStandard(r));
            summary.Cell(row, 13).Value = r.TestValue;
            summary.Cell(row, 14).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");

            if (raw == null) continue;

            // 原始记录页：与 IEC 同结构，但风量 CFM / 真空度 inH2O，并追加 Air Watts 与 Standard
            raw.Cell(row, 1).Value = r.RecId;
            raw.Cell(row, 2).Value = r.Sn;
            raw.Cell(row, 3).Value = r.ModelName;
            raw.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(raw, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(raw, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurement(raw, row, 7, Measurement(m, "Q"));
            WriteMeasurement(raw, row, 8, exportPower);
            WriteMeasurement(raw, row, 9, Measurement(m, "Eta"));
            WriteMeasurement(raw, row, 10, Measurement(m, "Eta1Current"));
            WriteMeasurement(raw, row, 11, Measurement(m, "Eta1Power"));
            WriteMeasurement(raw, row, 12, Measurement(m, "Eta1Flow"));
            WriteMeasurement(raw, row, 13, Measurement(m, "Eta1Vacuum"));
            WriteMeasurement(raw, row, 14, Measurement(m, "Vacuum"));
            raw.Cell(row, 15).Value = r.TestValue;
            raw.Cell(row, 16).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
            WriteMeasurement(raw, row, 17, Measurement(m, "OpenVacuum"));
            WriteMeasurement(raw, row, 18, Measurement(m, "OpenP2"));
            WriteMeasurement(raw, row, 19, Measurement(m, "OpenEta"));
            WriteMeasurement(raw, row, 20, Measurement(m, "VacPower"));
            WriteMeasurement(raw, row, 21, Measurement(m, "VacCurrent"));
            WriteMeasurement(raw, row, 22, Measurement(m, "VacQ"));
            WriteMeasurement(raw, row, 23, Measurement(m, "VacP2"));
            WriteMeasurement(raw, row, 24, Measurement(m, "VacEta"));
            WriteMeasurement(raw, row, 25, Measurement(m, "AirWatts"));
            raw.Cell(row, 26).Value = TestStandardCatalog.CodeOf(ResolveStandard(r));
        }
    }

    private static ReportMeasurement? Measurement(
        IReadOnlyDictionary<string, ReportMeasurement> map, string key)
        => map.TryGetValue(key, out var measurement) ? measurement : null;

    private static ReportMeasurement? ResolveExportPower(IReadOnlyDictionary<string, ReportMeasurement> map)
    {
        var exportP = Measurement(map, "ExportP");
        if (exportP is { IsMeasured: true }) return exportP;
        // 老记录 ExportP 为 0 且未记录测量元数据时，沿用旧版回退到 TestP2 的兼容行为。
        var testP2 = Measurement(map, "TestP2");
        return exportP?.Status == MeasurementStatus.Untested && testP2 is { IsMeasured: true }
            ? testP2
            : exportP;
    }

    /// <summary>实测值（含 0）写入数值单元格；未测试/无效/跳过/仪器异常留空。</summary>
    private static void WriteMeasurement(
        IXLWorksheet sheet, int row, int column, ReportMeasurement? measurement)
    {
        if (measurement is not { IsMeasured: true }) return;
        sheet.Cell(row, column).Value = measurement.Value!.Value;
    }

    private static void WriteMeasurementWithUnit(
        IXLWorksheet sheet, int row, int column, ReportMeasurement? measurement, string format)
    {
        if (measurement is not { IsMeasured: true }) return;
        sheet.Cell(row, column).Value = measurement.Display(format) + measurement.Unit;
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
