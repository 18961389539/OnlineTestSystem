using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using X = DocumentFormat.OpenXml.Spreadsheet;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 大数据量流式 Excel 导出：使用 OpenXmlWriter 直接向工作表部件顺序写行，
/// 不构造整本 ClosedXML 工作簿。输出先写临时文件，成功后重命名覆盖目标，失败/取消清理临时文件。
/// 工作表与字段布局保持与模板导出一致：国标/欧标走 IEC 公制列，美标走 ASTM CFM/inH₂O/AW 列，
/// 混合标准在同一工作簿内按标准分表（不混列、不换算）。
/// </summary>
public sealed class StreamingExcelExporter
{
    private const int TitleRow = 1;
    private const int HeaderRow = 2;
    private const int FirstDataRow = 3;

    private static readonly string[] IecSummaryHeaders =
    {
        "No.", "Barcode", "ModelName", "LineNum", "Input Power(W)", "Open Current(A)",
        "Blast Air Volume", "Inlet Power(W)", "Efficiency(%)", "Max Vacuum(kPa)",
        "Test Result", "Test Time"
    };

    private static readonly string[] IecRawHeaders =
    {
        "No.", "Barcode", "ModelName", "LineNum", "Input Power(W)", "Open Current(A)",
        "BlastAirVolume", "Inlet Power(W)", "Efficiency(%)", "Current(A)", "Power(W)",
        "Volume(m3/min)", "Vacuum1(kPa)", "Max Vacuum(kPa)", "Test Result", "Test Time",
        "Open Vacuum(kPa)", "Open Inlet Power(W)", "Open Efficiency(%)", "Closed Power(W)",
        "Closed Current(A)", "Closed Volume", "Closed Inlet Power(W)", "Closed Efficiency(%)",
        "Standard", "Air Watts(AW)"
    };

    private static readonly string[] AstmSummaryHeaders =
    {
        "No.", "Barcode", "ModelName", "LineNum", "Input Power(W)", "Open Current(A)",
        "Air Flow(CFM)", "Suction Power(W)", "Efficiency(%)", "Max Vacuum(inH2O)",
        "Air Watts(AW)", "Standard", "Test Result", "Test Time"
    };

    private static readonly string[] AstmRawHeaders =
    {
        "No.", "Barcode", "ModelName", "LineNum", "Input Power(W)", "Open Current(A)",
        "Air Flow(CFM)", "Suction Power(W)", "Efficiency(%)", "Current(A)", "Power(W)",
        "Air Flow 1(CFM)", "Vacuum1(inH2O)", "Max Vacuum(inH2O)", "Test Result", "Test Time",
        "Open Vacuum(inH2O)", "Open Inlet Power(W)", "Open Efficiency(%)", "Closed Power(W)",
        "Closed Current(A)", "Closed Air Flow(CFM)", "Closed Inlet Power(W)", "Closed Efficiency(%)",
        "Standard", "Air Watts(AW)"
    };

    public async Task ExportAsync(
        Func<CancellationToken, IAsyncEnumerable<IReadOnlyList<TestRecord>>> batchSource,
        long totalCount,
        bool hasMetric,
        bool hasUs,
        string outputPath,
        string rawSheetName,
        string astmRawSheetName,
        ExportProgressReporter progress,
        ExportCancellationHandler cancellation,
        CancellationToken ct = default)
    {
        if (!hasMetric && !hasUs) hasMetric = true;
        string tempPath = ExcelReportExporter.CreateTempPath(outputPath);
        bool success = false;
        var writers = new List<SheetWriter>();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ExcelReportExporter.EnsureDirectory(outputPath);

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            SheetWriter? metricSummary = null;
            SheetWriter? metricRaw = null;
            SheetWriter? usSummary = null;
            SheetWriter? usRaw = null;
            string xmlDir = Path.GetDirectoryName(outputPath) ?? string.Empty;
            int xmlIndex = 0;
            string NextXmlPath() => Path.Combine(
                xmlDir, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.sheet{xmlIndex++}.xml");

            if (hasMetric)
            {
                string summaryName = AllocateSheetName(
                    ExcelReportExporter.SanitizeSheetName(Path.GetFileNameWithoutExtension(outputPath)), usedNames);
                metricSummary = new SheetWriter(
                    NextXmlPath(), summaryName, "Online Test System", IecSummaryHeaders);
                writers.Add(metricSummary);

                string rawName = AllocateSheetName(
                    ExcelReportExporter.SanitizeSheetName(rawSheetName), usedNames);
                metricRaw = new SheetWriter(
                    NextXmlPath(), rawName, "Online Test System", IecRawHeaders);
                writers.Add(metricRaw);
            }

            if (hasUs)
            {
                string summaryName = AllocateSheetName(
                    ExcelReportExporter.SanitizeSheetName(ExcelReportExporter.AstmSummarySheetName), usedNames);
                usSummary = new SheetWriter(
                    NextXmlPath(), summaryName, "Online Test System - ASTM F558", AstmSummaryHeaders);
                writers.Add(usSummary);

                string rawName = AllocateSheetName(
                    ExcelReportExporter.SanitizeSheetName(astmRawSheetName), usedNames);
                usRaw = new SheetWriter(
                    NextXmlPath(), rawName,
                    "Online Test System - ASTM F558 Raw Records", AstmRawHeaders);
                writers.Add(usRaw);
            }

            var builder = new TestReportDataBuilder();
            var snapshots = new ExportSpecSnapshotCache();
            long processed = 0;
            await foreach (var batch in batchSource(cancellation.Token).WithCancellation(cancellation.Token))
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var record in batch)
                {
                    cancellation.WaitIfPaused();
                    if (ExcelReportExporter.ResolveStandard(record) == TestStandard.US && usSummary != null)
                        WriteUsRecord(usSummary, usRaw, builder, record, snapshots);
                    else if (metricSummary != null)
                        WriteMetricRecord(metricSummary, metricRaw, builder, record, snapshots);
                    else
                        WriteUsRecord(usSummary!, usRaw, builder, record, snapshots);
                    processed++;
                }
                progress.Report(processed);
            }

            cancellation.ThrowIfCancellationRequested();
            foreach (var writer in writers) writer.Finish();

            // 直接把临时工作表 XML 流式压缩进 xlsx 包，避免 OpenXml Packaging 把整张表缓存进内存。
            await WritePackageAsync(tempPath, writers, cancellation.Token);

            progress.Report(processed, force: true);
            cancellation.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
            success = true;
        }
        finally
        {
            foreach (var writer in writers)
            {
                writer.DisposeQuietly();
                ExcelReportExporter.TryDelete(writer.XmlPath);
            }
            if (!success) ExcelReportExporter.TryDelete(tempPath);
        }
    }

    private static string AllocateSheetName(string baseName, HashSet<string> used)
    {
        string candidate = baseName;
        int index = 2;
        while (!used.Add(candidate))
        {
            string suffix = $" ({index++})";
            string trimmed = baseName.Length + suffix.Length > 31
                ? baseName[..(31 - suffix.Length)]
                : baseName;
            candidate = trimmed + suffix;
        }
        return candidate;
    }

    private static async Task WritePackageAsync(
        string targetPath,
        IReadOnlyList<SheetWriter> writers,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var file = new FileStream(
            targetPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, useAsync: true);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);

        await WriteEntryTextAsync(zip, "[Content_Types].xml", BuildContentTypesXml(writers.Count), ct);
        await WriteEntryTextAsync(zip, "_rels/.rels", BuildRootRelsXml(), ct);
        await WriteEntryTextAsync(zip, "xl/workbook.xml", BuildWorkbookXml(writers), ct);
        await WriteEntryTextAsync(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(writers.Count), ct);

        await using (var stylesStream = zip.CreateEntry("xl/styles.xml", CompressionLevel.Optimal).Open())
        {
            using var stylesWriter = OpenXmlWriter.Create(
                stylesStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            stylesWriter.WriteStartDocument();
            stylesWriter.WriteElement(BuildStylesheet());
        }

        byte[] buffer = new byte[128 * 1024];
        for (int i = 0; i < writers.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var writer = writers[i];
            await using var source = new FileStream(
                writer.XmlPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            await using var entry = zip.CreateEntry(
                $"xl/worksheets/sheet{i + 1}.xml", CompressionLevel.Optimal).Open();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(buffer, ct);
                if (read == 0) break;
                await entry.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
    }

    private static async Task WriteEntryTextAsync(
        ZipArchive zip, string entryName, string content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var stream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        await using var writer = new StreamWriter(
            stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(content.AsMemory(), ct);
        await writer.FlushAsync(ct);
        ct.ThrowIfCancellationRequested();
    }

    private static string BuildContentTypesXml(int sheetCount)
    {
        var sb = new StringBuilder(1024);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (int i = 1; i <= sheetCount; i++)
        {
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        }
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static string BuildRootRelsXml()
        => "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
           "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
           "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
           "</Relationships>";

    private static string BuildWorkbookRelsXml(int sheetCount)
    {
        var sb = new StringBuilder(512);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (int i = 1; i <= sheetCount; i++)
        {
            sb.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
        }
        sb.Append($"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private static string BuildWorkbookXml(IReadOnlyList<SheetWriter> writers)
    {
        const string mainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string relNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var sb = new StringBuilder(512);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append($"<workbook xmlns=\"{mainNs}\" xmlns:r=\"{relNs}\"><sheets>");
        for (int i = 0; i < writers.Count; i++)
        {
            sb.Append($"<sheet name=\"{EscapeXmlAttribute(writers[i].Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        }
        sb.Append("</sheets></workbook>");
        return sb.ToString();
    }

    private static string EscapeXmlAttribute(string value)
        => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&apos;");

    private static void WriteMetricRecord(
        SheetWriter summary,
        SheetWriter? raw,
        TestReportDataBuilder builder,
        TestRecord r,
        ExportSpecSnapshotCache snapshots)
    {
        var m = builder.BuildMeasurements(r, snapshots.Get(r.SpecSnapshotJson));

        summary.BeginRow();
        summary.WriteText(1, r.RecId);
        summary.WriteText(2, r.Sn);
        summary.WriteText(3, r.ModelName);
        summary.WriteNumber(4, r.LineNum);
        WriteMeasuredNumber(summary, 5, m, "OpenPower");
        WriteMeasuredNumber(summary, 6, m, "OpenCurrent");
        WriteMeasuredWithUnit(summary, 7, m, "Q", "0.###");
        WriteMeasuredNumber(summary, 8, m, "TestP2");
        WriteMeasuredNumber(summary, 9, m, "TestEta");
        WriteMeasuredNumber(summary, 10, m, "Vacuum");
        summary.WriteText(11, r.TestValue);
        summary.WriteText(12, r.AddTime.ToString("yyyy-MM-dd HH:mm:ss"));
        summary.EndRow();

        if (raw == null) return;

        raw.BeginRow();
        raw.WriteText(1, r.RecId);
        raw.WriteText(2, r.Sn);
        raw.WriteText(3, r.ModelName);
        raw.WriteNumber(4, r.LineNum);
        WriteMeasuredNumber(raw, 5, m, "OpenPower");
        WriteMeasuredNumber(raw, 6, m, "OpenCurrent");
        WriteMeasuredWithUnit(raw, 7, m, "Q", "0.###");
        WriteMeasuredNumber(raw, 8, m, "TestP2");
        WriteMeasuredNumber(raw, 9, m, "TestEta");
        WriteMeasuredNumber(raw, 10, m, "Eta1Current");
        WriteMeasuredNumber(raw, 11, m, "Eta1Power");
        WriteMeasuredWithUnit(raw, 12, m, "Eta1Flow", "0.###");
        WriteMeasuredNumber(raw, 13, m, "Eta1Vacuum");
        WriteMeasuredNumber(raw, 14, m, "Vacuum");
        raw.WriteText(15, r.TestValue);
        raw.WriteText(16, r.AddTime.ToString("yyyy-MM-dd HH:mm:ss"));
        WriteMeasuredNumber(raw, 17, m, "OpenVacuum");
        WriteMeasuredNumber(raw, 18, m, "OpenP2");
        WriteMeasuredNumber(raw, 19, m, "OpenEta");
        WriteMeasuredNumber(raw, 20, m, "VacPower");
        WriteMeasuredNumber(raw, 21, m, "VacCurrent");
        WriteMeasuredNumber(raw, 22, m, "VacQ");
        WriteMeasuredNumber(raw, 23, m, "VacP2");
        WriteMeasuredNumber(raw, 24, m, "VacEta");
        raw.WriteText(25, r.Standard);
        WriteMeasuredNumber(raw, 26, m, "AirWatts");
        raw.EndRow();
    }

    private static void WriteUsRecord(
        SheetWriter summary,
        SheetWriter? raw,
        TestReportDataBuilder builder,
        TestRecord r,
        ExportSpecSnapshotCache snapshots)
    {
        var m = builder.BuildMeasurements(r, snapshots.Get(r.SpecSnapshotJson));
        var exportPower = ExcelReportExporter.ResolveExportPower(m);

        summary.BeginRow();
        summary.WriteText(1, r.RecId);
        summary.WriteText(2, r.Sn);
        summary.WriteText(3, r.ModelName);
        summary.WriteNumber(4, r.LineNum);
        WriteMeasuredNumber(summary, 5, m, "OpenPower");
        WriteMeasuredNumber(summary, 6, m, "OpenCurrent");
        WriteMeasuredNumber(summary, 7, m, "Q");
        WriteMeasurement(summary, 8, exportPower);
        WriteMeasuredNumber(summary, 9, m, "Eta");
        WriteMeasuredNumber(summary, 10, m, "Vacuum");
        WriteMeasuredNumber(summary, 11, m, "AirWatts");
        summary.WriteText(12, TestStandardCatalog.CodeOf(ExcelReportExporter.ResolveStandard(r)));
        summary.WriteText(13, r.TestValue);
        summary.WriteText(14, r.AddTime.ToString("yyyy-MM-dd HH:mm:ss"));
        summary.EndRow();

        if (raw == null) return;

        raw.BeginRow();
        raw.WriteText(1, r.RecId);
        raw.WriteText(2, r.Sn);
        raw.WriteText(3, r.ModelName);
        raw.WriteNumber(4, r.LineNum);
        WriteMeasuredNumber(raw, 5, m, "OpenPower");
        WriteMeasuredNumber(raw, 6, m, "OpenCurrent");
        WriteMeasuredNumber(raw, 7, m, "Q");
        WriteMeasurement(raw, 8, exportPower);
        WriteMeasuredNumber(raw, 9, m, "Eta");
        WriteMeasuredNumber(raw, 10, m, "Eta1Current");
        WriteMeasuredNumber(raw, 11, m, "Eta1Power");
        WriteMeasuredNumber(raw, 12, m, "Eta1Flow");
        WriteMeasuredNumber(raw, 13, m, "Eta1Vacuum");
        WriteMeasuredNumber(raw, 14, m, "Vacuum");
        raw.WriteText(15, r.TestValue);
        raw.WriteText(16, r.AddTime.ToString("yyyy-MM-dd HH:mm:ss"));
        WriteMeasuredNumber(raw, 17, m, "OpenVacuum");
        WriteMeasuredNumber(raw, 18, m, "OpenP2");
        WriteMeasuredNumber(raw, 19, m, "OpenEta");
        WriteMeasuredNumber(raw, 20, m, "VacPower");
        WriteMeasuredNumber(raw, 21, m, "VacCurrent");
        WriteMeasuredNumber(raw, 22, m, "VacQ");
        WriteMeasuredNumber(raw, 23, m, "VacP2");
        WriteMeasuredNumber(raw, 24, m, "VacEta");
        WriteMeasuredNumber(raw, 25, m, "AirWatts");
        raw.WriteText(26, TestStandardCatalog.CodeOf(ExcelReportExporter.ResolveStandard(r)));
        raw.EndRow();
    }

    private static void WriteMeasuredNumber(
        SheetWriter sheet, int column, IReadOnlyDictionary<string, ReportMeasurement> map, string key)
    {
        if (map.TryGetValue(key, out var measurement) && measurement.IsMeasured)
            sheet.WriteNumber(column, measurement.Value);
    }

    private static void WriteMeasuredWithUnit(
        SheetWriter sheet, int column, IReadOnlyDictionary<string, ReportMeasurement> map, string key, string format)
    {
        if (map.TryGetValue(key, out var measurement) && measurement.IsMeasured)
            sheet.WriteText(column, measurement.Display(format) + measurement.Unit);
    }

    private static void WriteMeasurement(SheetWriter sheet, int column, ReportMeasurement? measurement)
    {
        if (measurement is { IsMeasured: true })
            sheet.WriteNumber(column, measurement.Value);
    }

    private static X.Stylesheet BuildStylesheet()
    {
        var fonts = new X.Fonts(
            new X.Font(new X.FontSize { Val = 11 }, new X.FontName { Val = "Calibri" }),
            new X.Font(new X.Bold(), new X.FontSize { Val = 11 }, new X.FontName { Val = "Calibri" }))
        { Count = 2 };
        var fills = new X.Fills(
            new X.Fill(new X.PatternFill { PatternType = X.PatternValues.None }),
            new X.Fill(new X.PatternFill { PatternType = X.PatternValues.Gray125 }))
        { Count = 2 };
        var borders = new X.Borders(new X.Border()) { Count = 1 };
        var cellStyleFormats = new X.CellStyleFormats(new X.CellFormat()) { Count = 1 };
        var cellFormats = new X.CellFormats(
            new X.CellFormat { FontId = 0, FillId = 0, BorderId = 0, FormatId = 0 },
            new X.CellFormat { FontId = 1, FillId = 0, BorderId = 0, FormatId = 0, ApplyFont = true })
        { Count = 2 };
        var cellStyles = new X.CellStyles(new X.CellStyle { Name = "Normal", FormatId = 0, BuiltinId = 0 })
        { Count = 1 };
        return new X.Stylesheet(
            fonts,
            fills,
            borders,
            cellStyleFormats,
            cellFormats,
            cellStyles,
            new X.DifferentialFormats { Count = 0 },
            new X.TableStyles
            {
                Count = 0,
                DefaultTableStyle = "TableStyleMedium9",
                DefaultPivotStyle = "PivotStyleLight16"
            });
    }

    /// <summary>单工作表流式写入器：保持一个 OpenXmlWriter 打开，逐行写出并立即释放对象。</summary>
    private sealed class SheetWriter : IDisposable
    {
        private static readonly string[] ColumnNames = Enumerable.Range(1, 40)
            .Select(ColumnName)
            .ToArray();

        private readonly FileStream _stream;
        private readonly OpenXmlWriter _writer;
        private readonly X.Cell _textCell;
        private readonly X.Cell _numberCell;
        private readonly X.Cell _headerCell;
        private readonly X.InlineString _inlineString = new();
        private readonly X.Text _text = new();
        private readonly X.CellValue _cellValue = new();
        private int _rowIndex;
        private string _rowSuffix = string.Empty;
        private bool _closed;

        public SheetWriter(string xmlPath, string name, string title, string[] headers)
        {
            XmlPath = xmlPath;
            Name = name;
            _stream = new FileStream(xmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
            _writer = OpenXmlWriter.Create(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            // 复用元素对象，避免逐单元格构造 OpenXmlElement 造成大量短命分配。
            _textCell = new X.Cell { DataType = X.CellValues.InlineString };
            _numberCell = new X.Cell { DataType = X.CellValues.Number };
            _headerCell = new X.Cell { DataType = X.CellValues.InlineString, StyleIndex = 1 };

            _writer.WriteStartElement(new X.Worksheet());
            _writer.WriteStartElement(new X.SheetData());

            BeginRow();
            WriteText(1, title, style: 1);
            EndRow();

            BeginRow();
            for (int i = 0; i < headers.Length; i++)
                WriteText(i + 1, headers[i], style: 1);
            EndRow();
        }

        public string XmlPath { get; }

        public string Name { get; }

        public void BeginRow()
        {
            _rowIndex = _rowIndex == 0 ? TitleRow : _rowIndex + 1;
            _rowSuffix = _rowIndex.ToString(CultureInfo.InvariantCulture);
            _writer.WriteStartElement(new X.Row { RowIndex = (uint)_rowIndex });
        }

        public void EndRow() => _writer.WriteEndElement();

        public void WriteText(int column, string? value, uint style = 0)
        {
            if (string.IsNullOrEmpty(value)) return;
            var cell = style == 0 ? _textCell : _headerCell;
            cell.CellReference = ColumnNames[column - 1] + _rowSuffix;
            _writer.WriteStartElement(cell);
            _writer.WriteStartElement(_inlineString);
            _writer.WriteStartElement(_text);
            _writer.WriteString(value);
            _writer.WriteEndElement();
            _writer.WriteEndElement();
            _writer.WriteEndElement();
        }

        public void WriteNumber(int column, double? value, uint style = 0)
        {
            if (!value.HasValue || !double.IsFinite(value.Value)) return;
            _numberCell.CellReference = ColumnNames[column - 1] + _rowSuffix;
            _writer.WriteStartElement(_numberCell);
            _cellValue.Text = value.Value.ToString("R", CultureInfo.InvariantCulture);
            _writer.WriteElement(_cellValue);
            _writer.WriteEndElement();
        }

        private static string ColumnName(int column)
        {
            Span<char> buffer = stackalloc char[3];
            int pos = buffer.Length;
            int value = column;
            while (value > 0)
            {
                value--;
                buffer[--pos] = (char)('A' + value % 26);
                value /= 26;
            }
            return new string(buffer[pos..]);
        }

        public void Finish()
        {
            if (_closed) return;
            _writer.WriteEndElement(); // sheetData
            _writer.WriteEndElement(); // worksheet
            _writer.Dispose();
            _stream.Dispose();
            _closed = true;
        }

        public void DisposeQuietly()
        {
            if (_closed) return;
            try
            {
                Finish();
            }
            catch
            {
                try { _writer.Dispose(); } catch { }
                try { _stream.Dispose(); } catch { }
                _closed = true;
            }
        }

        public void Dispose() => DisposeQuietly();
    }

}
