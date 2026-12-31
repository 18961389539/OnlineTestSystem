using System.Data;
using System.Diagnostics;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using X = DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 大数据量导出验收：冻结范围分批读取、OpenXmlWriter 流式 xlsx、分批模板导出对比、
/// CSV 导出、取消响应与临时文件清理。
/// </summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class LargeExportStreamingTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _reportDirectory;
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public LargeExportStreamingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_export_large_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _reportDirectory = FindReportDirectory();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "export.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task BatchReader_ReadsFrozenScope_ExcludesNewRows_AndSkipsSampleJson()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        var seed = Enumerable.Range(0, 50)
            .Select(i => MetricRecord($"B{i:D3}", start.AddSeconds(i), i))
            .ToList();
        seed[0].SamplePointsJson = new string('S', 20_000);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.AddRange(seed);
            await db.SaveChangesAsync();
        }

        long maxRowId = await _repo.GetMaxRowIdAsync();
        var counts = await _repo.GetFrozenRecordCountsAsync(new HistoryRecordQuery(), maxRowId);
        Assert.Equal(50, counts.Total);

        var reader = _repo.CreateExportBatchReader();
        var ids = new List<string>();
        bool inserted = false;
        await foreach (var batch in reader.ReadAsync(new HistoryRecordQuery(), maxRowId, batchSize: 12))
        {
            Assert.InRange(batch.Count, 1, 12);
            ids.AddRange(batch.Select(x => x.RecId));
            // 读取第一批后新增记录：冻结的 rowid 上界保证新记录不会混进导出。
            if (!inserted)
            {
                inserted = true;
                await using var db = await _factory.CreateDbContextAsync();
                db.TestRecords.Add(MetricRecord("NEW-AFTER-FREEZE", start.AddDays(1), 999));
                await db.SaveChangesAsync();
            }
        }

        Assert.Equal(50, ids.Count);
        Assert.Equal(50, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("NEW-AFTER-FREEZE", ids);

        // 批次投影不加载 SamplePointsJson 大字段，测量字段仍完整。
        var projected = (await CollectAsync(reader.ReadAsync(
            new HistoryRecordQuery(), maxRowId, batchSize: 100))).SelectMany(x => x).ToList();
        Assert.All(projected, r => Assert.Equal(string.Empty, r.SamplePointsJson));
        var sample = Assert.Single(projected, r => r.RecId == "B000");
        Assert.Equal(50, sample.TestQ);
        Assert.Equal(400, sample.TestOpenPower);
        Assert.False(string.IsNullOrWhiteSpace(sample.SpecSnapshotJson));
    }

    [Fact]
    public async Task StreamingExport_MixedStandards_WritesAllFieldsAndUnits_WithoutMissingOrDuplicateRows()
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        var metric = Enumerable.Range(0, 60)
            .Select(i => MetricRecord($"M{i:D3}", start.AddSeconds(i), i))
            .ToList();
        var us = Enumerable.Range(0, 40)
            .Select(i => UsRecord($"U{i:D3}", start.AddSeconds(60 + i), i))
            .ToList();
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.AddRange(metric);
            db.TestRecords.AddRange(us);
            await db.SaveChangesAsync();
        }

        long maxRowId = await _repo.GetMaxRowIdAsync();
        var scope = await _repo.GetExportStandardScopeAsync(new HistoryRecordQuery(), maxRowId);
        Assert.True(scope.HasMetric);
        Assert.True(scope.HasUs);

        string output = Path.Combine(_tempDir, "stream_mixed.xlsx");
        var progressList = new List<ExportProgressInfo>();
        var progress = new ExportProgressReporter(100, progressList.Add, intervalMs: 0);
        using var cancellation = new ExportCancellationHandler();
        var reader = _repo.CreateExportBatchReader();
        await new StreamingExcelExporter().ExportAsync(
            token => reader.ReadAsync(new HistoryRecordQuery(), maxRowId, batchSize: 13, token),
            totalCount: 100,
            hasMetric: true,
            hasUs: true,
            output,
            "Raw Records",
            "ASTM Raw Records",
            progress,
            cancellation);

        Assert.True(File.Exists(output));
        Assert.Equal(100, progress.Completed);
        Assert.NotEmpty(progressList);
        Assert.Equal(100, progressList[^1].Completed);

        using var wb = new XLWorkbook(output);
        Assert.Equal(4, wb.Worksheets.Count);
        var metricSummary = wb.Worksheet("stream_mixed");
        var metricRaw = wb.Worksheet("Raw Records");
        var usSummary = wb.Worksheet("ASTM F558");
        var usRaw = wb.Worksheet("ASTM Raw Records");

        Assert.Equal(2 + 60, metricSummary.LastRowUsed()!.RowNumber());
        Assert.Equal(2 + 60, metricRaw.LastRowUsed()!.RowNumber());
        Assert.Equal(2 + 40, usSummary.LastRowUsed()!.RowNumber());
        Assert.Equal(2 + 40, usRaw.LastRowUsed()!.RowNumber());

        Assert.Equal("No.", metricSummary.Cell(2, 1).GetString());
        Assert.Equal("Blast Air Volume", metricSummary.Cell(2, 7).GetString());
        Assert.Equal("Air Flow(CFM)", usSummary.Cell(2, 7).GetString());
        Assert.Equal("Max Vacuum(inH2O)", usSummary.Cell(2, 10).GetString());
        Assert.Equal("Air Watts(AW)", usSummary.Cell(2, 11).GetString());
        Assert.Equal("Standard", usSummary.Cell(2, 12).GetString());

        var metricIds = Enumerable.Range(3, 60).Select(r => metricSummary.Cell(r, 1).GetString()).ToList();
        Assert.Equal(60, metricIds.Count);
        Assert.Equal(60, metricIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(metric.Select(x => x.RecId).OrderBy(x => x, StringComparer.Ordinal),
            metricIds.OrderBy(x => x, StringComparer.Ordinal));

        var usIds = Enumerable.Range(3, 40).Select(r => usSummary.Cell(r, 1).GetString()).ToList();
        Assert.Equal(40, usIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(us.Select(x => x.RecId).OrderBy(x => x, StringComparer.Ordinal),
            usIds.OrderBy(x => x, StringComparer.Ordinal));

        // 抽查公制记录：Q 带单位文本、真空度 kPa、标准列写入原始 Standard。
        int metricRow = FindRow(metricSummary, "M011");
        Assert.Equal("SN-M011", metricSummary.Cell(metricRow, 2).GetString());
        Assert.Equal("OK", metricSummary.Cell(metricRow, 11).GetString());
        Assert.Equal("51.1L/s", metricSummary.Cell(metricRow, 7).GetString());
        Assert.Equal(10, metricSummary.Cell(metricRow, 10).GetDouble(), 3);
        Assert.Equal("CN", metricRaw.Cell(metricRow, 25).GetString());
        Assert.Equal(10, metricRaw.Cell(metricRow, 14).GetDouble(), 3);
        Assert.Equal(205, metricRaw.Cell(metricRow, 18).GetDouble(), 3);
        Assert.Equal(26, metricRaw.LastColumnUsed()!.ColumnNumber());

        // 抽查美标记录：CFM / inH2O / AW 与 Standard 列。
        int usRow = FindRow(usSummary, "U007");
        Assert.Equal(78.5, usSummary.Cell(usRow, 7).GetDouble(), 3);
        Assert.Equal(210, usSummary.Cell(usRow, 8).GetDouble(), 3);
        Assert.Equal(32.5, usSummary.Cell(usRow, 9).GetDouble(), 3);
        Assert.Equal(22.5, usSummary.Cell(usRow, 10).GetDouble(), 3);
        Assert.Equal(48.2, usSummary.Cell(usRow, 11).GetDouble(), 3);
        Assert.Equal("US", usSummary.Cell(usRow, 12).GetString());
        Assert.Equal("US", usRaw.Cell(usRow, 26).GetString());
        Assert.Equal(48.2, usRaw.Cell(usRow, 25).GetDouble(), 3);
    }

    [Fact]
    public async Task BatchedTemplateExport_MatchesSingleTemplateExport_ForMixedStandards()
    {
        var start = new DateTime(2026, 12, 30, 9, 0, 0);
        var metric = Enumerable.Range(0, 12)
            .Select(i => MetricRecord($"BM{i:D3}", start.AddSeconds(i), i))
            .ToList();
        var us = Enumerable.Range(0, 8)
            .Select(i => UsRecord($"BU{i:D3}", start.AddSeconds(100 + i), i))
            .ToList();
        var all = metric.Concat(us).ToList();

        string syncDir = Path.Combine(_tempDir, "sync");
        string batchDir = Path.Combine(_tempDir, "batch");
        Directory.CreateDirectory(syncDir);
        Directory.CreateDirectory(batchDir);
        string syncOutput = Path.Combine(syncDir, "report.xlsx");
        string batchOutput = Path.Combine(batchDir, "report.xlsx");

        new ExcelReportExporter().ExportRecordsRouted(all, _reportDirectory, syncOutput, "Raw Records", "ASTM Raw Records");

        var progress = new ExportProgressReporter(all.Count);
        using var cancellation = new ExportCancellationHandler();
        await new ExcelReportExporter().ExportRecordsRoutedBatchedAsync(
            _ => AsBatchesAsync(all, 5),
            all.Count,
            hasMetric: true,
            hasUs: true,
            _reportDirectory,
            batchOutput,
            "Raw Records",
            "ASTM Raw Records",
            progress,
            cancellation);

        Assert.Equal(all.Count, progress.Completed);
        Assert.False(Directory.EnumerateFiles(batchDir, "*.tmp.xlsx").Any());

        using var a = new XLWorkbook(syncOutput);
        using var b = new XLWorkbook(batchOutput);
        Assert.Equal(a.Worksheets.Count, b.Worksheets.Count);
        for (int s = 1; s <= a.Worksheets.Count; s++)
        {
            var wa = a.Worksheet(s);
            var wbSheet = b.Worksheet(s);
            Assert.Equal(wa.Name, wbSheet.Name);
            Assert.Equal(wa.LastRowUsed()?.RowNumber(), wbSheet.LastRowUsed()?.RowNumber());
            int maxRow = wa.LastRowUsed()?.RowNumber() ?? 0;
            int maxCol = wa.LastColumnUsed()?.ColumnNumber() ?? 0;
            for (int r = 1; r <= maxRow; r++)
            {
                for (int c = 1; c <= maxCol; c++)
                {
                    string expected = CellText(wa.Cell(r, c));
                    string actual = CellText(wbSheet.Cell(r, c));
                    Assert.True(expected == actual,
                        $"sheet {wa.Name} cell {r},{c}: expected '{expected}' actual '{actual}'");
                }
            }
        }
    }

    [Fact]
    public async Task CsvExport_WritesAllRowsWithUnits_AndEscapesSpecialCharacters()
    {
        var start = new DateTime(2026, 12, 30, 10, 0, 0);
        var records = new List<TestRecord>
        {
            MetricRecord("C1", start, 0),
            MetricRecord("C2", start.AddMinutes(1), 1),
            UsRecord("C3", start.AddMinutes(2), 0)
        };
        records[0].ModelName = "MODEL,\"QUOTED\"";

        string output = Path.Combine(_tempDir, "export.csv");
        var progress = new ExportProgressReporter(records.Count);
        using var cancellation = new ExportCancellationHandler();
        await new CsvRecordExporter().ExportAsync(
            _ => AsBatchesAsync(records, 2), output, progress, cancellation);

        Assert.True(File.Exists(output));
        Assert.Equal(3, progress.Completed);
        string[] lines = await File.ReadAllLinesAsync(output);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("RecId,Sn,ModelName", lines[0]);
        Assert.Contains("\"MODEL,\"\"QUOTED\"\"\"", lines.Single(x => x.Contains("C1")));
        Assert.Contains("US", lines.Single(x => x.Contains("C3")));
        Assert.Contains("CFM", lines.Single(x => x.Contains("C3")));
        Assert.Contains("inH2O", lines.Single(x => x.Contains("C3")));
        Assert.False(Directory.EnumerateFiles(_tempDir, "*.tmp.xlsx").Any());
    }

    [Fact]
    public async Task StreamingExport_CancelMidway_RespondsQuickly_AndCleansTempFiles()
    {
        string output = Path.Combine(_tempDir, "cancel.xlsx");
        using var cancellation = new ExportCancellationHandler();
        var progress = new ExportProgressReporter(50_000, p =>
        {
            if (p.Completed >= 100) cancellation.Cancel();
        }, intervalMs: 0);

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StreamingExcelExporter().ExportAsync(
                token => SyntheticBatchesAsync(50_000, 200, token),
                totalCount: 50_000,
                hasMetric: true,
                hasUs: false,
                output,
                "Raw Records",
                "ASTM Raw Records",
                progress,
                cancellation));
        sw.Stop();

        Assert.True(sw.Elapsed <= TimeSpan.FromSeconds(2),
            $"取消响应耗时 {sw.ElapsedMilliseconds} ms");
        Assert.False(File.Exists(output));
        Assert.Empty(Directory.EnumerateFiles(_tempDir, "*.tmp.xlsx"));
    }

    [Fact]
    public async Task StreamingExport_100kRows_ExtraMemoryPeakAtMost150MB_AndAllRowsExported()
    {
        const int total = 100_000;
        await SeedStreamingRowsRawAsync(total);
        long maxRowId = await _repo.GetMaxRowIdAsync();
        var counts = await _repo.GetFrozenRecordCountsAsync(new HistoryRecordQuery(), maxRowId);
        Assert.Equal(total, counts.Total);

        string output = Path.Combine(_tempDir, "stream_100k.xlsx");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long baseline = GC.GetTotalMemory(forceFullCollection: true);
        long peak = baseline;
        using var samplerCts = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!samplerCts.IsCancellationRequested)
            {
                long now = GC.GetTotalMemory(forceFullCollection: false);
                if (now > peak) peak = now;
                try
                {
                    await Task.Delay(20, samplerCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });

        var progress = new ExportProgressReporter(total);
        using var cancellation = new ExportCancellationHandler();
        var reader = _repo.CreateExportBatchReader();
        var sw = Stopwatch.StartNew();
        await new StreamingExcelExporter().ExportAsync(
            token => reader.ReadAsync(new HistoryRecordQuery(), maxRowId, ExportPolicy.BatchSize, token),
            totalCount: total,
            hasMetric: true,
            hasUs: false,
            output,
            "Raw Records",
            "ASTM Raw Records",
            progress,
            cancellation);
        sw.Stop();

        samplerCts.Cancel();
        await sampler;
        long peakDelta = peak - baseline;
        Console.WriteLine(
            $"BENCH 100k export elapsed={sw.ElapsedMilliseconds}ms " +
            $"peakDelta={peakDelta / 1024.0 / 1024.0:F1}MB rows={progress.Completed}");

        Assert.Equal(total, progress.Completed);
        Assert.True(peakDelta <= 150L * 1024 * 1024,
            $"额外内存峰值 {peakDelta / 1024.0 / 1024.0:F1} MB 超过 150 MB");
        Assert.True(File.Exists(output));
        Assert.Equal(total + 2, CountWorksheetRows(output, sheetIndex: 2));
    }

    [Fact]
    public void ProgressReporter_ThrottlesCallbacks_ButAlwaysExposesActualCompletedRows()
    {
        var reports = new List<ExportProgressInfo>();
        var reporter = new ExportProgressReporter(1000, reports.Add, intervalMs: 10_000);
        reporter.Increment(100);
        reporter.Increment(100);
        Assert.Single(reports);
        Assert.Equal(200, reporter.Completed);
        reporter.Complete();
        Assert.Equal(2, reports.Count);
        Assert.Equal(1000, reports[^1].Completed);
        Assert.Equal(100, reports[^1].Percent);
    }

    private async Task SeedStreamingRowsRawAsync(int count)
    {
        string snapshot = Snap(TestStandard.CN);
        var start = new DateTime(2026, 12, 30, 0, 0, 0);
        await using var db = await _factory.CreateDbContextAsync();
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync();

        var cols = new List<(string Name, string Type, bool NotNull)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info('testrecord')";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                cols.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(3) != 0));
        }

        string names = string.Join(",", cols.Select(c => $"\"{c.Name}\""));
        string exprs = string.Join(",", cols.Select(c => StreamingRawExpr(c.Name, c.Type, c.NotNull, start)));
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandTimeout = 300;
            cmd.CommandText =
                $"WITH RECURSIVE cnt(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM cnt WHERE x < {count}) " +
                $"INSERT INTO testrecord ({names}) SELECT {exprs} FROM cnt";
            var snapParam = cmd.CreateParameter();
            snapParam.ParameterName = "$snap";
            snapParam.Value = snapshot;
            cmd.Parameters.Add(snapParam);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static string StreamingRawExpr(string name, string type, bool notNull, DateTime start) => name switch
    {
        "RecId" => "printf('L%08d', x)",
        "Sn" => "printf('SN%08d', x)",
        "ModelName" => "'BIG-EXPORT'",
        "TestValue" => "CASE WHEN x % 20 = 0 THEN 'NG' ELSE 'OK' END",
        "AddTime" => $"strftime('%Y-%m-%d %H:%M:%S', '{start:yyyy-MM-dd HH:mm:ss}', '+' || x || ' seconds')",
        "Unit" => "'L/s'",
        "Standard" => "'CN'",
        "SpecSnapshotJson" => "$snap",
        "SamplePointsJson" => "''",
        "LineNum" => "1",
        "TestQ" => "50.0",
        "TestOpenPower" => "400.0",
        "TestOpenCurrent" => "2.0",
        "TestVacuum" => "10.0",
        "TestP2" => "200.0",
        "TestEta" => "30.0",
        "TestQ1" => "49.0",
        "TestVacuum1" => "9.0",
        "TestOpenP2" => "205.0",
        "TestOpenVac" => "5.0",
        "TestOpenEta" => "31.0",
        "TestPow1" => "210.0",
        "TestCur1" => "2.1",
        "ExportP" => "210.0",
        "ExportEta" => "'30'",
        "ExportEfficiencyPct" => "30.0",
        "ExportAirWatts" => "20.0",
        "TestVacPower" => "220.0",
        "TestVacCurrent" => "1.2",
        "TestVacQ" => "48.0",
        "TestVacP2" => "215.0",
        "TestVacEta" => "32.0",
        _ => type.ToUpperInvariant() switch
        {
            "INTEGER" => "0",
            "REAL" => "0.0",
            _ => notNull ? "''" : "NULL"
        }
    };

    private static int CountWorksheetRows(string xlsxPath, int sheetIndex)
    {
        using var document = SpreadsheetDocument.Open(xlsxPath, false);
        var wbPart = document.WorkbookPart!;
        var sheet = wbPart.Workbook.Sheets!.Elements<X.Sheet>().ElementAt(sheetIndex - 1);
        var wsPart = (WorksheetPart)wbPart.GetPartById(sheet.Id!.Value!);
        using var reader = OpenXmlReader.Create(wsPart);
        int rows = 0;
        while (reader.Read())
        {
            if (reader.ElementType == typeof(X.Row) && reader.IsStartElement) rows++;
        }
        return rows;
    }

    private static async Task<List<IReadOnlyList<TestRecord>>> CollectAsync(
        IAsyncEnumerable<IReadOnlyList<TestRecord>> source)
    {
        var result = new List<IReadOnlyList<TestRecord>>();
        await foreach (var item in source) result.Add(item);
        return result;
    }

    private static async IAsyncEnumerable<IReadOnlyList<TestRecord>> AsBatchesAsync(
        IReadOnlyList<TestRecord> records,
        int batchSize)
    {
        for (int i = 0; i < records.Count; i += batchSize)
        {
            yield return records.Skip(i).Take(batchSize).ToList();
        }
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<IReadOnlyList<TestRecord>> SyntheticBatchesAsync(
        int total,
        int batchSize,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        int id = 0;
        while (id < total)
        {
            ct.ThrowIfCancellationRequested();
            var batch = new List<TestRecord>(batchSize);
            for (int i = 0; i < batchSize && id < total; i++, id++)
                batch.Add(MetricRecord($"S{id:D6}", start.AddSeconds(id), id));
            yield return batch;
            await Task.Yield();
        }
    }

    private static int FindRow(IXLWorksheet sheet, string recId)
    {
        for (int r = 3; r <= sheet.LastRowUsed()!.RowNumber(); r++)
        {
            if (sheet.Cell(r, 1).GetString() == recId) return r;
        }
        throw new InvalidOperationException($"Record {recId} not found in sheet {sheet.Name}.");
    }

    private static string CellText(IXLCell cell) => cell.GetString();

    private static string Snap(TestStandard standard) => SpecSnapshot.From(
        new VacuumModelSetting
        {
            Standard = standard,
            FlowUnit = standard == TestStandard.US ? FlowUnit.Cfm : FlowUnit.LiterPerSecond,
            RotateVol = standard == TestStandard.US ? 120 : 220,
            RatedFrequencyHz = standard == TestStandard.US ? 60 : 50,
            QLo = 40,
            QHi = 80,
            OpenPowerLo = 0,
            OpenPowerHi = 800,
            OpenCurLo = 0,
            OpenCurHi = 10,
            EnableOpenTest = true,
            EnableVacTest = true
        },
        new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

    private static TestRecord MetricRecord(string recId, DateTime time, int i) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = "METRIC-MODEL",
        LineNum = 1,
        Standard = "CN",
        Unit = "L/s",
        AddTime = time,
        TestValue = i % 5 == 0 ? "NG" : "OK",
        TestQ = 50 + i * 0.1,
        TestOpenPower = 400,
        TestOpenCurrent = 2,
        TestP2 = 200,
        TestEta = 30,
        TestVacuum = 10,
        TestVacuum1 = 9,
        TestQ1 = 49,
        TestCur1 = 2.1,
        TestPow1 = 210,
        TestOpenVac = 5,
        TestOpenP2 = 205,
        TestOpenEta = 31,
        TestVacPower = 220,
        TestVacCurrent = 1.2,
        TestVacQ = 48,
        TestVacP2 = 215,
        TestVacEta = 32,
        ExportP = 210,
        ExportEta = "30",
        ExportEfficiencyPct = 30,
        ExportAirWatts = 20,
        SpecSnapshotJson = Snap(TestStandard.CN)
    };

    private static TestRecord UsRecord(string recId, DateTime time, int i) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = "US-MODEL",
        LineNum = 1,
        Standard = "US",
        Unit = "CFM",
        AddTime = time,
        TestValue = "OK",
        TestQ = 78.5,
        TestOpenPower = 690,
        TestOpenCurrent = 3.4,
        TestVacuum = 22.5,
        TestVacuum1 = 15.2,
        TestQ1 = 74.2,
        TestCur1 = 3.1,
        TestPow1 = 600,
        ExportP = 210,
        ExportEfficiencyPct = 32.5,
        ExportEta = "32.5",
        ExportAirWatts = 48.2,
        SpecSnapshotJson = Snap(TestStandard.US)
    };

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private static string FindReportDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "OnlineTestSystem.Wpf", "Report");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Report template directory not found.");
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
