using System.Globalization;
using System.Text;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 超大数据量 CSV 导出（流式，UTF-8 BOM，Excel 可直接打开）：
/// 每批只保留当前记录，字段与 Excel 导出口径一致，并显式带标准与单位列，混合标准也不混单位。
/// 输出先写临时文件，成功后重命名，失败/取消清理临时文件。
/// </summary>
public sealed class CsvRecordExporter
{
    private static readonly string[] Headers =
    {
        "RecId", "Sn", "ModelName", "LineNum", "Standard", "TestValue", "TestTime",
        "InputPower(W)", "OpenCurrent(A)", "AirFlow", "AirFlowUnit", "InletPower(W)", "Efficiency(%)",
        "Step1Current(A)", "Step1Power(W)", "Step1AirFlow", "Step1AirFlowUnit", "Step1Vacuum",
        "MaxVacuum", "MaxVacuumUnit",
        "OpenVacuum", "OpenInletPower(W)", "OpenEfficiency(%)",
        "ClosedPower(W)", "ClosedCurrent(A)", "ClosedAirFlow", "ClosedAirFlowUnit",
        "ClosedInletPower(W)", "ClosedEfficiency(%)", "AirWatts(AW)"
    };

    public async Task ExportAsync(
        Func<CancellationToken, IAsyncEnumerable<IReadOnlyList<TestRecord>>> batchSource,
        string outputPath,
        ExportProgressReporter progress,
        ExportCancellationHandler cancellation,
        CancellationToken ct = default)
    {
        string tempPath = ExcelReportExporter.CreateTempPath(outputPath);
        bool success = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ExcelReportExporter.EnsureDirectory(outputPath);

            await using (var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                await writer.WriteLineAsync(string.Join(',', Headers));
                var builder = new TestReportDataBuilder();
                var snapshots = new ExportSpecSnapshotCache();
                long processed = 0;

                await foreach (var batch in batchSource(cancellation.Token).WithCancellation(cancellation.Token))
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var record in batch)
                    {
                        cancellation.WaitIfPaused();
                        var m = builder.BuildMeasurements(record, snapshots.Get(record.SpecSnapshotJson));
                        var standard = ExcelReportExporter.ResolveStandard(record);
                        await writer.WriteLineAsync(BuildLine(record, m, standard));
                        processed++;
                    }
                    await writer.FlushAsync(cancellation.Token);
                    progress.Report(processed);
                }

                await writer.FlushAsync(cancellation.Token);
                cancellation.ThrowIfCancellationRequested();
                progress.Report(processed, force: true);
            }

            cancellation.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
            success = true;
        }
        finally
        {
            if (!success) ExcelReportExporter.TryDelete(tempPath);
        }
    }

    private static string BuildLine(
        TestRecord record,
        IReadOnlyDictionary<string, ReportMeasurement> m,
        TestStandard standard)
    {
        var values = new List<string>(Headers.Length)
        {
            record.RecId,
            record.Sn,
            record.ModelName,
            record.LineNum.ToString(CultureInfo.InvariantCulture),
            TestStandardCatalog.CodeOf(standard),
            record.TestValue,
            record.AddTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Num(m, "OpenPower"),
            Num(m, "OpenCurrent"),
            Num(m, "Q"),
            Unit(m, "Q"),
            Num(m, "TestP2"),
            Num(m, "Eta"),
            Num(m, "Eta1Current"),
            Num(m, "Eta1Power"),
            Num(m, "Eta1Flow"),
            Unit(m, "Eta1Flow"),
            Num(m, "Eta1Vacuum"),
            Num(m, "Vacuum"),
            Unit(m, "Vacuum"),
            Num(m, "OpenVacuum"),
            Num(m, "OpenP2"),
            Num(m, "OpenEta"),
            Num(m, "VacPower"),
            Num(m, "VacCurrent"),
            Num(m, "VacQ"),
            Unit(m, "VacQ"),
            Num(m, "VacP2"),
            Num(m, "VacEta"),
            Num(m, "AirWatts")
        };
        return string.Join(',', values.Select(Escape));
    }

    private static string Num(IReadOnlyDictionary<string, ReportMeasurement> map, string key)
        => map.TryGetValue(key, out var measurement) && measurement.IsMeasured
            ? measurement.Value!.Value.ToString("R", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string Unit(IReadOnlyDictionary<string, ReportMeasurement> map, string key)
        => map.TryGetValue(key, out var measurement) ? measurement.Unit : string.Empty;

    private static string Escape(string? value)
    {
        string text = value ?? string.Empty;
        if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
