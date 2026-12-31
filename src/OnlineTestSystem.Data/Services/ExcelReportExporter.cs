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

        EnsureDirectory(outputPath);
        string tempPath = CreateTempPath(outputPath);
        try
        {
            File.Copy(templatePath, tempPath, overwrite: true);
            using (var workbook = new XLWorkbook(tempPath))
            {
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
            }
            File.Move(tempPath, outputPath, overwrite: true);
            return outputPath;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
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

        EnsureDirectory(outputPath);
        string tempPath = CreateTempPath(outputPath);
        try
        {
            File.Copy(iecTemplate, tempPath, overwrite: true);
            using (var workbook = new XLWorkbook(tempPath))
            {
                FillIecSheets(workbook, metricRecords, outputPath, rawSheetName);

                using var astmSource = new XLWorkbook(astmTemplate);
                string summaryName = UniqueSheetName(workbook, AstmSummarySheetName);
                string rawName = UniqueSheetName(workbook, SanitizeSheetName(astmRawSheetName));
                astmSource.Worksheet(1).CopyTo(workbook, summaryName);
                astmSource.Worksheet(2).CopyTo(workbook, rawName);

                FillAstmSheets(workbook.Worksheet(summaryName), workbook.Worksheet(rawName), usRecords, rawName);
                workbook.Save();
            }
            File.Move(tempPath, outputPath, overwrite: true);
            return outputPath;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    // ── IEC / 公制布局 ──────────────────────────────────────────────────

    private static void FillIecSheets(
        XLWorkbook workbook,
        IReadOnlyList<TestRecord> records,
        string outputPath,
        string rawSheetName)
    {
        var layout = PrepareIecLayout(workbook, outputPath, rawSheetName);
        for (int i = 0; i < records.Count; i++)
            layout.WriteRow(records[i], 3 + i);
    }

    /// <summary>准备 IEC 模板的汇总/原始记录两张表（解保护、重命名、补齐派生列表头）。</summary>
    private static IecLayout PrepareIecLayout(XLWorkbook workbook, string outputPath, string rawSheetName)
    {
        var sheet1 = workbook.Worksheet(1);
        if (sheet1.IsProtected) sheet1.Unprotect();

        // Sheet 名不能直接用文件名：Excel 限制 31 字符、且不允许 [ ] : * ? / \
        // （文件名允许的字符集比 Sheet 名宽）。超限时 ClosedXML 会抛异常，
        // 而这时模板已经复制成输出文件，用户会得到一个打不开的残留 xlsx + 一个报错。
        sheet1.Name = SanitizeSheetName(Path.GetFileNameWithoutExtension(outputPath));

        IXLWorksheet? sheet2 = null;
        if (workbook.Worksheets.Count >= 2)
        {
            sheet2 = workbook.Worksheet(2);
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
        }

        return new IecLayout(sheet1, sheet2);
    }

    /// <summary>IEC 布局逐行写出（汇总页 + 原始记录页），模板导出与分批导出共用。</summary>
    private sealed class IecLayout
    {
        private readonly IXLWorksheet _summary;
        private readonly IXLWorksheet? _raw;
        private readonly TestReportDataBuilder _builder = new();
        private readonly ExportSpecSnapshotCache _snapshots = new();

        public IecLayout(IXLWorksheet summary, IXLWorksheet? raw)
        {
            _summary = summary;
            _raw = raw;
        }

        public void WriteRow(TestRecord r, int row)
        {
            var m = _builder.BuildMeasurements(r, _snapshots.Get(r.SpecSnapshotJson));

            _summary.Cell(row, 1).Value = r.RecId;
            _summary.Cell(row, 2).Value = r.Sn;
            _summary.Cell(row, 3).Value = r.ModelName;
            _summary.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(_summary, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(_summary, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurementWithUnit(_summary, row, 7, Measurement(m, "Q"), "0.###");
            WriteMeasurement(_summary, row, 8, Measurement(m, "TestP2"));
            WriteMeasurement(_summary, row, 9, Measurement(m, "TestEta"));
            WriteMeasurement(_summary, row, 10, Measurement(m, "Vacuum"));
            _summary.Cell(row, 11).Value = r.TestValue;
            _summary.Cell(row, 12).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");

            if (_raw == null) return;

            _raw.Cell(row, 1).Value = r.RecId;
            _raw.Cell(row, 2).Value = r.Sn;
            _raw.Cell(row, 3).Value = r.ModelName;
            _raw.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(_raw, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(_raw, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurementWithUnit(_raw, row, 7, Measurement(m, "Q"), "0.###");
            WriteMeasurement(_raw, row, 8, Measurement(m, "TestP2"));
            WriteMeasurement(_raw, row, 9, Measurement(m, "TestEta"));
            WriteMeasurement(_raw, row, 10, Measurement(m, "Eta1Current"));
            WriteMeasurement(_raw, row, 11, Measurement(m, "Eta1Power"));
            WriteMeasurementWithUnit(_raw, row, 12, Measurement(m, "Eta1Flow"), "0.###");
            WriteMeasurement(_raw, row, 13, Measurement(m, "Eta1Vacuum"));
            WriteMeasurement(_raw, row, 14, Measurement(m, "Vacuum"));
            _raw.Cell(row, 15).Value = r.TestValue;
            _raw.Cell(row, 16).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
            WriteMeasurement(_raw, row, 17, Measurement(m, "OpenVacuum"));
            WriteMeasurement(_raw, row, 18, Measurement(m, "OpenP2"));
            WriteMeasurement(_raw, row, 19, Measurement(m, "OpenEta"));
            WriteMeasurement(_raw, row, 20, Measurement(m, "VacPower"));
            WriteMeasurement(_raw, row, 21, Measurement(m, "VacCurrent"));
            WriteMeasurement(_raw, row, 22, Measurement(m, "VacQ"));
            WriteMeasurement(_raw, row, 23, Measurement(m, "VacP2"));
            WriteMeasurement(_raw, row, 24, Measurement(m, "VacEta"));
            _raw.Cell(row, 25).Value = r.Standard;
            WriteMeasurement(_raw, row, 26, Measurement(m, "AirWatts"));
        }
    }

    // ── ASTM F558 / 美标布局 ────────────────────────────────────────────

    private static void FillAstmSheets(
        IXLWorksheet summary,
        IXLWorksheet? raw,
        IReadOnlyList<TestRecord> records,
        string rawSheetName)
    {
        var layout = PrepareAstmLayout(summary, raw, rawSheetName);
        for (int i = 0; i < records.Count; i++)
            layout.WriteRow(records[i], 3 + i);
    }

    private static AstmLayout PrepareAstmLayout(
        IXLWorksheet summary,
        IXLWorksheet? raw,
        string rawSheetName)
    {
        if (summary.IsProtected) summary.Unprotect();
        // 汇总页名称由模板（ASTM F558）或混合导出时的唯一命名决定，这里不再重命名，避免覆盖调用方指定的唯一名

        if (raw != null)
        {
            if (raw.IsProtected) raw.Unprotect();
            raw.Name = DistinctSheetName(SanitizeSheetName(rawSheetName), summary.Name);
        }

        return new AstmLayout(summary, raw);
    }

    /// <summary>ASTM 布局逐行写出（汇总页 + 原始记录页），模板导出与分批导出共用。</summary>
    private sealed class AstmLayout
    {
        private readonly IXLWorksheet _summary;
        private readonly IXLWorksheet? _raw;
        private readonly TestReportDataBuilder _builder = new();
        private readonly ExportSpecSnapshotCache _snapshots = new();

        public AstmLayout(IXLWorksheet summary, IXLWorksheet? raw)
        {
            _summary = summary;
            _raw = raw;
        }

        public void WriteRow(TestRecord r, int row)
        {
            var m = _builder.BuildMeasurements(r, _snapshots.Get(r.SpecSnapshotJson));
            var exportPower = ResolveExportPower(m);

            // 汇总页：Air Flow(CFM) / Suction Power(W) / Efficiency(%) / Max Vacuum(inH2O) / Air Watts(AW)
            _summary.Cell(row, 1).Value = r.RecId;
            _summary.Cell(row, 2).Value = r.Sn;
            _summary.Cell(row, 3).Value = r.ModelName;
            _summary.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(_summary, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(_summary, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurement(_summary, row, 7, Measurement(m, "Q"));
            WriteMeasurement(_summary, row, 8, exportPower);
            WriteMeasurement(_summary, row, 9, Measurement(m, "Eta"));
            WriteMeasurement(_summary, row, 10, Measurement(m, "Vacuum"));
            WriteMeasurement(_summary, row, 11, Measurement(m, "AirWatts"));
            _summary.Cell(row, 12).Value = TestStandardCatalog.CodeOf(ResolveStandard(r));
            _summary.Cell(row, 13).Value = r.TestValue;
            _summary.Cell(row, 14).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");

            if (_raw == null) return;

            // 原始记录页：与 IEC 同结构，但风量 CFM / 真空度 inH2O，并追加 Air Watts 与 Standard
            _raw.Cell(row, 1).Value = r.RecId;
            _raw.Cell(row, 2).Value = r.Sn;
            _raw.Cell(row, 3).Value = r.ModelName;
            _raw.Cell(row, 4).Value = r.LineNum;
            WriteMeasurement(_raw, row, 5, Measurement(m, "OpenPower"));
            WriteMeasurement(_raw, row, 6, Measurement(m, "OpenCurrent"));
            WriteMeasurement(_raw, row, 7, Measurement(m, "Q"));
            WriteMeasurement(_raw, row, 8, exportPower);
            WriteMeasurement(_raw, row, 9, Measurement(m, "Eta"));
            WriteMeasurement(_raw, row, 10, Measurement(m, "Eta1Current"));
            WriteMeasurement(_raw, row, 11, Measurement(m, "Eta1Power"));
            WriteMeasurement(_raw, row, 12, Measurement(m, "Eta1Flow"));
            WriteMeasurement(_raw, row, 13, Measurement(m, "Eta1Vacuum"));
            WriteMeasurement(_raw, row, 14, Measurement(m, "Vacuum"));
            _raw.Cell(row, 15).Value = r.TestValue;
            _raw.Cell(row, 16).Value = r.AddTime.ToString("yyyy-MM-dd HH:mm:ss");
            WriteMeasurement(_raw, row, 17, Measurement(m, "OpenVacuum"));
            WriteMeasurement(_raw, row, 18, Measurement(m, "OpenP2"));
            WriteMeasurement(_raw, row, 19, Measurement(m, "OpenEta"));
            WriteMeasurement(_raw, row, 20, Measurement(m, "VacPower"));
            WriteMeasurement(_raw, row, 21, Measurement(m, "VacCurrent"));
            WriteMeasurement(_raw, row, 22, Measurement(m, "VacQ"));
            WriteMeasurement(_raw, row, 23, Measurement(m, "VacP2"));
            WriteMeasurement(_raw, row, 24, Measurement(m, "VacEta"));
            WriteMeasurement(_raw, row, 25, Measurement(m, "AirWatts"));
            _raw.Cell(row, 26).Value = TestStandardCatalog.CodeOf(ResolveStandard(r));
        }
    }

    // ── 分批模板导出（2001～20000 条）──────────────────────────────────

    /// <summary>
    /// 分批读取并填充 ClosedXML 模板：记录集合不会一次性进入内存，只保留当前批次与工作簿；
    /// 输出先写临时文件，全部成功后再重命名覆盖目标，失败/取消自动清理临时文件。
    /// </summary>
    public async Task<string> ExportRecordsRoutedBatchedAsync(
        Func<CancellationToken, IAsyncEnumerable<IReadOnlyList<TestRecord>>> batchSource,
        long totalCount,
        bool hasMetric,
        bool hasUs,
        string reportDirectory,
        string outputPath,
        string rawSheetName,
        string astmRawSheetName,
        ExportProgressReporter progress,
        ExportCancellationHandler cancellation,
        CancellationToken ct = default)
    {
        string tempPath = CreateTempPath(outputPath);
        try
        {
            long processed = 0;
            using (var workbook = PrepareBatchWorkbook(
                out IecLayout? iecLayout,
                out AstmLayout? astmLayout,
                hasMetric,
                hasUs,
                reportDirectory,
                tempPath,
                outputPath,
                rawSheetName,
                astmRawSheetName))
            {
                long metricRows = 0;
                long usRows = 0;
                await foreach (var batch in batchSource(ct).WithCancellation(ct))
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var record in batch)
                    {
                        cancellation.WaitIfPaused();
                        if (ResolveStandard(record) == TestStandard.US && astmLayout != null)
                            astmLayout.WriteRow(record, 3 + (int)usRows++);
                        else if (iecLayout != null)
                            iecLayout.WriteRow(record, 3 + (int)metricRows++);
                        else
                            astmLayout!.WriteRow(record, 3 + (int)usRows++);
                        processed++;
                    }
                    progress.Report(processed);
                }

                cancellation.ThrowIfCancellationRequested();
                workbook.Save();
            }

            cancellation.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
            progress.Report(processed, force: true);
            return outputPath;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static XLWorkbook PrepareBatchWorkbook(
        out IecLayout? iecLayout,
        out AstmLayout? astmLayout,
        bool hasMetric,
        bool hasUs,
        string reportDirectory,
        string tempPath,
        string outputPath,
        string rawSheetName,
        string astmRawSheetName)
    {
        iecLayout = null;
        astmLayout = null;

        if (hasMetric)
        {
            string iecTemplate = Path.Combine(reportDirectory, IecTemplateFileName);
            if (!File.Exists(iecTemplate))
                throw new FileNotFoundException("Excel report template not found.", iecTemplate);
            EnsureDirectory(outputPath);
            File.Copy(iecTemplate, tempPath, overwrite: true);
            var workbook = new XLWorkbook(tempPath);
            try
            {
                iecLayout = PrepareIecLayout(workbook, outputPath, rawSheetName);
                if (hasUs)
                {
                    string astmTemplate = Path.Combine(reportDirectory, AstmTemplateFileName);
                    if (!File.Exists(astmTemplate))
                        throw new FileNotFoundException("Excel report template not found.", astmTemplate);
                    using var astmSource = new XLWorkbook(astmTemplate);
                    string summaryName = UniqueSheetName(workbook, AstmSummarySheetName);
                    string rawName = UniqueSheetName(workbook, SanitizeSheetName(astmRawSheetName));
                    astmSource.Worksheet(1).CopyTo(workbook, summaryName);
                    astmSource.Worksheet(2).CopyTo(workbook, rawName);
                    astmLayout = PrepareAstmLayout(workbook.Worksheet(summaryName), workbook.Worksheet(rawName), rawName);
                }
                return workbook;
            }
            catch
            {
                workbook.Dispose();
                throw;
            }
        }

        string usTemplate = Path.Combine(reportDirectory, AstmTemplateFileName);
        if (!File.Exists(usTemplate))
            throw new FileNotFoundException("Excel report template not found.", usTemplate);
        EnsureDirectory(outputPath);
        File.Copy(usTemplate, tempPath, overwrite: true);
        var usWorkbook = new XLWorkbook(tempPath);
        try
        {
            var summary = usWorkbook.Worksheet(1);
            var raw = usWorkbook.Worksheets.Count >= 2 ? usWorkbook.Worksheet(2) : null;
            astmLayout = PrepareAstmLayout(summary, raw, astmRawSheetName);
            return usWorkbook;
        }
        catch
        {
            usWorkbook.Dispose();
            throw;
        }
    }

    internal static string CreateTempPath(string outputPath)
    {
        string dir = Path.GetDirectoryName(outputPath) ?? string.Empty;
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return Path.Combine(dir, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp.xlsx");
    }

    internal static void EnsureDirectory(string outputPath)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    internal static ReportMeasurement? Measurement(
        IReadOnlyDictionary<string, ReportMeasurement> map, string key)
        => map.TryGetValue(key, out var measurement) ? measurement : null;

    internal static ReportMeasurement? ResolveExportPower(IReadOnlyDictionary<string, ReportMeasurement> map)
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
