using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的导出部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// </summary>
public sealed partial class QualityStatsViewModel
{
    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (_summary == null || !_summary.HasData)
        {
            UiNotifier.Info(Loc.T("QaExportEmpty", "There is nothing to export yet."));
            return;
        }

        try
        {
            // 过程能力与周期对比是惰性计算的层：导出完整 CSV 前先补齐，
            // 避免「导出内容取决于之前点过哪些页签/按钮」。
            await EnsureCapabilityAsync();
            await EnsureComparisonLoadedAsync();
            if (_summary == null || !_summary.HasData)
            {
                UiNotifier.Info(Loc.T("QaExportEmpty", "There is nothing to export yet."));
                return;
            }

            string dir = Path.Combine(
                string.IsNullOrWhiteSpace(App.ExportDirectory)
                    ? Path.Combine(AppContext.BaseDirectory, "Exports")
                    : App.ExportDirectory,
                "Quality");
            Directory.CreateDirectory(dir);

            string path = Path.Combine(dir, $"Quality_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllText(path, BuildCsv(_summary, _alerts), new UTF8Encoding(true));

            UiNotifier.Success(Loc.F("QaExportDone", "Statistics exported: {0}", path));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Quality statistics export failed");
            UiNotifier.Error(Loc.F("QaExportFailed", "Export failed: {0}", ex.Message));
        }
    }

    private string BuildCsv(QualitySummary summary, IReadOnlyList<QualityAlert> alerts)
    {
        string totalLabel = Loc.T("QaKpiTotal", "Total tested");
        string okLabel = Loc.T("QaKpiOk", "OK");
        string ngLabel = Loc.T("QaKpiNg", "NG");
        string yieldLabel = Loc.T("QaKpiYield", "Yield");

        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("WinQuality", "Quality Statistics"));
        sb.AppendLine($"{Escape(Loc.T("CsvRange", "Range"))},{summary.From:yyyy-MM-dd},{summary.To:yyyy-MM-dd}");
        sb.AppendLine($"{Escape(Loc.T("QaModel", "Model"))},{Escape(summary.ModelName ?? Loc.T("QaAllModels", "All models"))}");
        sb.AppendLine($"{Escape(totalLabel)},{summary.Total},{Escape(okLabel)},{summary.Ok},{Escape(ngLabel)},{summary.Ng},{Escape(yieldLabel)},{summary.YieldPercent:0.0}%");
        sb.AppendLine();

        if (summary.DataHealth.HasData)
        {
            var health = summary.DataHealth;
            sb.AppendLine(Escape(Loc.T("QaDataHealthTitle", "Data quality health")));
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthScore", "Completeness score"))},{health.ScorePercent.ToString("0.0", CultureInfo.InvariantCulture)}%");
            sb.AppendLine($"{Escape(Loc.T("QaColStatus", "Status"))},{Escape(DataHealthStatusLabel(health.Status))}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthTraceability", "SN traceability"))},{health.TraceabilityPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.TraceableRecords}/{health.TotalRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthSnapshot", "Specification snapshot"))},{health.SnapshotPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.ValidSnapshotRecords}/{health.TotalRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthEnvironment", "Environment data"))},{health.EnvironmentPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.UsableEnvironmentRecords}/{health.TotalRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthNgLocation", "NG cause location"))},{health.NgLocationPercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.LocatedNgRecords}/{health.NgRecords}");
            sb.AppendLine($"{Escape(Loc.T("QaDataHealthCapabilitySamples", "Capability samples"))},{health.CapabilitySamplePercent.ToString("0.0", CultureInfo.InvariantCulture)}%,{health.SufficientCapabilitySeries}/{health.CapabilitySeries}");
            sb.AppendLine();
        }

        if (Comparisons.Count > 0)
        {
            sb.AppendLine(Escape(Loc.T("QaCompareTitle", "Period and benchmark comparison")));
            sb.AppendLine(string.Join(',', new[]
            {
                Loc.T("QaCompareDimension", "Comparison"),
                Loc.T("CsvRange", "Range"),
                Loc.T("QaCompareTotal", "Units"),
                Loc.T("QaKpiYield", "Yield"),
                Loc.T("QaCompareYieldDelta", "Delta yield"),
                Loc.T("QaCompareWorstCpk", "Worst Cpk"),
                Loc.T("QaCompareCpkDelta", "Delta Cpk"),
                Loc.T("QaKpiTakt", "Average takt"),
                Loc.T("QaCompareTaktDelta", "Delta takt")
            }.Select(Escape)));
            foreach (var row in Comparisons)
            {
                sb.Append(Escape(row.TitleText)).Append(',')
                  .Append(Escape(row.RangeText)).Append(',')
                  .Append(Escape(row.TotalText)).Append(',')
                  .Append(Escape(row.YieldText)).Append(',')
                  .Append(Escape(row.YieldDeltaText)).Append(',')
                  .Append(Escape(row.CpkText)).Append(',')
                  .Append(Escape(row.CpkDeltaText)).Append(',')
                  .Append(Escape(row.TaktText)).Append(',')
                  .Append(Escape(row.TaktDeltaText)).AppendLine();
            }
            sb.AppendLine();
        }

        sb.AppendLine($"{Escape(Loc.T("CsvGroup", "Group"))},{Escape(totalLabel)},{Escape(okLabel)},{Escape(ngLabel)},{Escape(yieldLabel)}%");
        foreach (var bucket in summary.Buckets)
        {
            sb.Append(Escape(bucket.Label)).Append(',')
              .Append(bucket.Total).Append(',')
              .Append(bucket.Ok).Append(',')
              .Append(bucket.Ng).Append(',')
              .Append(bucket.YieldPercent.ToString("0.0", CultureInfo.InvariantCulture)).AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine($"{Escape(Loc.T("QaGrpNgPareto", "NG causes (Pareto)"))},{Escape(Loc.T("QaColCount", "Count"))},{Escape(Loc.T("QaColPercent", "Share"))},{Escape(Loc.T("QaColCumulative", "Cumulative"))}");
        foreach (var reason in summary.NgReasons)
        {
            sb.Append(Escape(ItemLabel(reason.Key))).Append(',')
              .Append(reason.Count).Append(',')
              .Append(reason.Percent.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
              .Append(reason.CumulativePercent.ToString("0.0", CultureInfo.InvariantCulture)).AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine(string.Join(',', new[]
        {
            Loc.T("QaColModel", "Model"),
            Loc.T("QaColSpec", "Spec version"),
            Loc.T("CsvSpecFrom", "Spec from"),
            Loc.T("QaColItem", "Item"),
            Loc.T("QaColSamples", "Samples"),
            Loc.T("QaColMean", "Mean"),
            Loc.T("QaColLimits", "Limits"),
            Loc.T("QaColCp", "Cp"),
            Loc.T("QaColCpk", "Cpk"),
            Loc.T("QaColPp", "Pp"),
            Loc.T("QaColPpk", "Ppk"),
            Loc.T("CsvLimitSource", "Limit source")
        }.Select(Escape)));
        foreach (var row in summary.Capability)
        {
            sb.Append(Escape(row.ModelName)).Append(',')
              .Append(row.SpecFrom?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(Escape(ItemLabel(row.ItemKey))).Append(',')
              .Append(row.Count).Append(',')
              .Append(row.Mean.ToString("0.####", CultureInfo.InvariantCulture)).Append(',')
              .Append(row.Lsl?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Usl?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Cp?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Cpk?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Pp?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(row.Ppk?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
              .Append(Escape(Loc.T("CsvSnapshot", "snapshot"))).AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine($"{Escape(Loc.T("CsvTaktAverage", "Average takt"))},{summary.Takt.AverageSeconds:0.0}");
        sb.AppendLine($"{Escape(Loc.T("CsvTaktMedian", "Takt median"))},{summary.Takt.MedianSeconds:0.0}");
        sb.AppendLine($"{Escape(Loc.T("CsvTaktP95", "Takt P95"))},{summary.Takt.P95Seconds:0.0}");
        sb.AppendLine($"{Escape(Loc.T("QaKpiUph", "Units per hour"))},{summary.Takt.UnitsPerHour:0.0}");
        sb.AppendLine($"{Escape(Loc.T("CsvLineStops", "Line stops"))},{summary.Takt.IdleCount}");
        sb.AppendLine($"{Escape(Loc.T("CsvLineStopSeconds", "Line stop seconds"))},{summary.Takt.IdleSeconds:0.0}");

        if (alerts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(string.Join(',', new[]
            {
                Loc.T("QaAlerts", "Alerts"),
                Loc.T("QaAlertColKind", "Kind"),
                Loc.T("QaAlertColRule", "Rule"),
                Loc.T("QaAlertColModel", "Model"),
                Loc.T("QaAlertColItem", "Item"),
                Loc.T("QaAlertColSeverity", "Severity"),
                Loc.T("QaAlertColStatus", "Status"),
                Loc.T("QaAlertColDetected", "Detected"),
                Loc.T("QaFrom", "From"),
                Loc.T("QaTo", "To"),
                Loc.T("QaColSamples", "Samples"),
                Loc.T("CsvViolations", "Violations"),
                Loc.T("CsvCl", "CL"),
                Loc.T("CsvUcl", "UCL"),
                Loc.T("CsvLcl", "LCL"),
                Loc.T("RptValue", "Value"),
                Loc.T("CsvBy", "By"),
                Loc.T("QaAlertDisposition", "Disposition")
            }.Select(Escape)));
            foreach (var alert in alerts)
            {
                sb.Append(Escape(KindLabel(alert.Kind))).Append(',')
                  .Append(Escape(RuleLabel(alert.RuleKey))).Append(',')
                  .Append(Escape(alert.ModelName)).Append(',')
                  .Append(Escape(string.IsNullOrEmpty(alert.ItemKey)
                      ? Loc.T("QaAlertWholeUnit", "Whole unit")
                      : ItemLabel(alert.ItemKey))).Append(',')
                  .Append(Escape(alert.Severity == QualityAlertSeverity.Critical
                      ? Loc.T("QaSeverityCritical", "Critical")
                      : Loc.T("QaSeverityWarning", "Warning"))).Append(',')
                  .Append(Escape(StatusLabel(alert.Status))).Append(',')
                  .Append(alert.DetectedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(alert.WindowStart.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(alert.WindowEnd.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(alert.SampleCount).Append(',')
                  .Append(alert.ViolationCount).Append(',')
                  .Append(alert.CenterLine?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(alert.Ucl?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(alert.Lcl?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(alert.Value?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(Escape(string.IsNullOrEmpty(alert.AcknowledgedBy) ? alert.ResolvedBy : alert.AcknowledgedBy)).Append(',')
                  .Append(Escape(alert.Disposition)).AppendLine();
            }
        }

        return sb.ToString();
    }

    private static string DataHealthStatusLabel(QualityDataHealthStatus status) => status switch
    {
        QualityDataHealthStatus.Healthy => Loc.T("QaDataHealthHealthy", "Healthy"),
        QualityDataHealthStatus.Critical => Loc.T("QaDataHealthCritical", "Critical"),
        QualityDataHealthStatus.NoData => Loc.T("QaDataHealthNoData", "No records"),
        _ => Loc.T("QaDataHealthWatch", "Needs attention")
    };

    private static string Escape(string? value)
    {
        string text = value ?? string.Empty;
        if (!text.Contains(',') && !text.Contains('"') && !text.Contains('\n')) return text;
        return '"' + text.Replace("\"", "\"\"") + '"';
    }

    // ── 联动 ───────────────────────────────────────────────────────────────

    partial void OnFromDateChanged(DateTime value) => TriggerRefresh();

    partial void OnToDateChanged(DateTime value) => TriggerRefresh();

    partial void OnSelectedGroupChanged(QualityOption<QualityGroupBy>? value) => TriggerRefresh();

    partial void OnSelectedModelChanged(QualityOption<string>? value) => TriggerRefresh();

    partial void OnSelectedStandardChanged(QualityOption<string>? value) => TriggerRefresh();

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == 2) _ = EnsureCapabilityAsync();
        if (value == 3) _ = EnsureInsightsAsync();
        if (value == 4) _ = EnsureAdvancedAsync();
        if (value == 5) _ = EnsureSpcAsync();
        if (value == 6) _ = EnsureCurveAsync();
    }
}
