using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualitySpcViewModel 的导出部分（partial 拆分，主文件为 QualitySpcViewModel.cs）。
///
/// <para>
/// SPC 过程监控的结论必须能带走：控制限、Cp/Cpk、异常点与趋势预警要能交给上游或归档，
/// 否则过程监控只能停留在「本机看一次」。
/// </para>
///
/// <para>
/// 导出口径必须与界面一致：规格限（LSL/USL，来自冻结的配方快照）与统计控制限
/// （LCL/CL/UCL，来自过程自身波动）分列在不同段落，绝不互相替代；
/// 异常点带原始记录号，可直接回查测试记录。
/// </para>
/// </summary>
public partial class QualitySpcViewModel
{
    /// <summary>
    /// 导出根目录覆盖。留空时用 <see cref="App.ExportDirectory"/>（未配置则落到程序目录下的 Exports）。
    /// 单独留这个口子是为了让单测能写进临时目录，而不是污染安装目录。
    /// </summary>
    public string? ExportDirectoryOverride { get; set; }

    /// <summary>导出 SPC 过程监控报告为 CSV。</summary>
    [RelayCommand]
    private void ExportCsv()
    {
        if (_report == null || !_report.HasData)
        {
            UiNotifier.Info(Loc.T("QaExportEmpty", "There is nothing to export yet."));
            return;
        }

        try
        {
            string root = !string.IsNullOrWhiteSpace(ExportDirectoryOverride)
                ? ExportDirectoryOverride!
                : string.IsNullOrWhiteSpace(App.ExportDirectory)
                    ? Path.Combine(AppContext.BaseDirectory, "Exports")
                    : App.ExportDirectory;

            string dir = Path.Combine(root, "Quality");
            Directory.CreateDirectory(dir);

            string path = Path.Combine(dir, $"QualitySpc_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllText(path, BuildSpcCsv(_report), new UTF8Encoding(true));

            UiNotifier.Success(Loc.F("QaExportDone", "Statistics exported: {0}", path));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SPC report export failed");
            UiNotifier.Error(Loc.F("QaExportFailed", "Export failed: {0}", ex.Message));
        }
    }

    /// <summary>
    /// 把 SPC 报告拼成 CSV 文本。纯函数，便于单测逐段核对内容。
    /// </summary>
    public string BuildSpcCsv(SpcReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;

        // ── 数据口径 ─────────────────────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvTitle", "SPC process monitoring"));
        sb.AppendLine($"{Escape(Loc.T("CsvRange", "Range"))},{report.From:yyyy-MM-dd},{report.To:yyyy-MM-dd}");
        if (report.LineNum.HasValue)
            sb.AppendLine($"{Escape(Loc.T("QaLine", "Line"))},{report.LineNum.Value}");
        if (!string.IsNullOrWhiteSpace(report.StandardFilter))
            sb.AppendLine($"{Escape(Loc.T("QaStandard", "Standard"))},{Escape(report.StandardFilter!)}");
        sb.AppendLine($"{Escape(Loc.T("QaSpcCsvFormalSamples", "Formal samples"))},{report.Scope.FormalRecords}");
        sb.AppendLine(
            $"{Escape(Loc.T("QaSpcCsvExcluded", "Excluded"))}," +
            $"{Escape(Loc.T("QaSpcCsvExcludedSimulation", "simulation"))} {report.Scope.ExcludedSimulation} / " +
            $"{Escape(Loc.T("QaSpcCsvExcludedEquipment", "equipment anomaly"))} {report.Scope.ExcludedEquipment} / " +
            $"{Escape(Loc.T("QaSpcCsvExcludedInvalid", "invalid"))} {report.Scope.ExcludedInvalid}");
        sb.AppendLine();

        // ── 统计分组 ─────────────────────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionGroups", "Statistical groups"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaSpcCsvColGroup", "Group")),
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColFrom", "From")),
            Escape(Loc.T("QaColSamples", "Samples")),
            Escape(Loc.T("QaKpiNg", "NG")),
        }));
        for (int i = 0; i < report.Groups.Count; i++)
        {
            var g = report.Groups[i];
            sb.AppendLine(string.Join(",", new[]
            {
                $"G{i + 1}",
                Escape(g.ModelName),
                Escape(g.Standard),
                Escape(g.VersionLabel),
                g.SpecFrom.ToString("yyyy-MM-dd HH:mm", inv),
                g.RecordCount.ToString(inv),
                g.NgCount.ToString(inv),
            }));
        }
        sb.AppendLine();

        // ── 过程能力（规格限口径）──────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionCapability", "Process capability (spec limits)"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColItem", "Item")),
            Escape(Loc.T("QaSpcCsvColUnit", "Unit")),
            Escape(Loc.T("QaColSamples", "Samples")),
            Escape(Loc.T("QaSpcCsvColMean", "Mean")),
            "LSL", "USL", "Cp", "Cpk", "Pp", "Ppk",
            Escape(Loc.T("QaSpcCsvColSigmaWithin", "Sigma within")),
            Escape(Loc.T("QaSpcCsvColSigmaOverall", "Sigma overall")),
        }));
        foreach (var g in report.Groups)
        {
            foreach (var item in g.Items)
            {
                var cap = item.Capability;
                sb.AppendLine(string.Join(",", new[]
                {
                    Escape(g.ModelName),
                    Escape(g.Standard),
                    Escape(g.VersionLabel),
                    Escape(item.ItemKey),
                    Escape(item.Unit),
                    cap.Count.ToString(inv),
                    Num(cap.Mean),
                    Num(cap.Lsl),
                    Num(cap.Usl),
                    Num(cap.Cp),
                    Num(cap.Cpk),
                    Num(cap.Pp),
                    Num(cap.Ppk),
                    Num(cap.SigmaWithin),
                    Num(cap.SigmaOverall),
                }));
            }
        }
        sb.AppendLine();

        // ── 统计控制限（过程波动口径，与规格限分开）────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionControl", "Statistical control limits (process variation)"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColItem", "Item")),
            Escape(Loc.T("QaSpcCsvColChart", "Chart")),
            Escape(Loc.T("QaColSamples", "Samples")),
            "CL", "UCL", "LCL",
            Escape(Loc.T("QaSpcCsvColSpecLsl", "Spec LSL")),
            Escape(Loc.T("QaSpcCsvColSpecUsl", "Spec USL")),
        }));
        foreach (var g in report.Groups)
        {
            foreach (var item in g.Items)
            {
                foreach (var series in ControlSeries(item))
                {
                    sb.AppendLine(string.Join(",", new[]
                    {
                        Escape(g.ModelName),
                        Escape(g.Standard),
                        Escape(g.VersionLabel),
                        Escape(item.ItemKey),
                        Escape(series.Key),
                        series.SampleCount.ToString(inv),
                        Num(series.CenterLine),
                        Num(series.UpperControlLimit),
                        Num(series.LowerControlLimit),
                        Num(item.Lsl),
                        Num(item.Usl),
                    }));
                }
            }
        }
        sb.AppendLine();

        // ── 异常点（带原始记录号，可直接回查）────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionViolations", "Out-of-control points"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColItem", "Item")),
            Escape(Loc.T("QaSpcCsvColChart", "Chart")),
            Escape(Loc.T("QaSpcColTime", "Time")),
            Escape(Loc.T("QaSpcColRecord", "Record")),
            Escape(Loc.T("QaSpcColValue", "Value")),
            Escape(Loc.T("QaSpcColLimit", "Limit")),
            Escape(Loc.T("QaSpcCsvColSide", "Side")),
            Escape(Loc.T("QaSpcCsvColRule", "Rule")),
        }));
        foreach (var g in report.Groups)
        {
            foreach (var item in g.Items)
            {
                foreach (var v in item.Violations)
                {
                    sb.AppendLine(string.Join(",", new[]
                    {
                        Escape(g.ModelName),
                        Escape(g.Standard),
                        Escape(g.VersionLabel),
                        Escape(item.ItemKey),
                        Escape(v.ChartKey),
                        v.Time.ToString("yyyy-MM-dd HH:mm:ss", inv),
                        Escape(v.RecId),
                        Num(v.Value),
                        Num(v.Limit),
                        Escape(v.LimitSide),
                        Escape(v.RuleKey),
                    }));
                }
            }
        }
        sb.AppendLine();

        // ── 质量趋势预警 ─────────────────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionWarnings", "Quality trend warnings"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColItem", "Item")),
            Escape(Loc.T("QaSpcCsvColUnit", "Unit")),
            Escape(Loc.T("QaSpcCsvColRecentCount", "Recent count")),
            Escape(Loc.T("QaSpcCsvColBaselineCount", "Baseline count")),
            Escape(Loc.T("QaSpcCsvColRecentMean", "Recent mean")),
            Escape(Loc.T("QaSpcCsvColBaselineMean", "Baseline mean")),
            Escape(Loc.T("QaSpcCsvColDeltaPct", "Delta %")),
            Escape(Loc.T("QaSpcCsvColStillInSpec", "Still in spec")),
            Escape(Loc.T("QaSpcCsvColAction", "Suggested action")),
            Escape(Loc.T("QaSpcCsvColMessage", "Message")),
        }));
        foreach (var w in report.TrendWarnings)
        {
            sb.AppendLine(string.Join(",", new[]
            {
                Escape(w.ModelName),
                Escape(w.Standard),
                Escape(w.VersionLabel),
                Escape(w.ItemKey),
                Escape(w.Unit),
                w.RecentCount.ToString(inv),
                w.BaselineCount.ToString(inv),
                Num(w.RecentMean),
                Num(w.BaselineMean),
                Num(w.DeltaPercent),
                w.StillInSpec ? "Y" : "N",
                Escape(w.SuggestedActionKey),
                Escape(w.Message),
            }));
        }
        sb.AppendLine();

        // ── 相关性 ───────────────────────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionCorrelation", "Correlation"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColItemA", "Item A")),
            Escape(Loc.T("QaSpcCsvColItemB", "Item B")),
            Escape(Loc.T("QaColSamples", "Samples")),
            "r", "p",
        }));
        foreach (var g in report.Groups)
        {
            foreach (var c in g.Correlations)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    Escape(g.ModelName),
                    Escape(g.Standard),
                    Escape(g.VersionLabel),
                    Escape(c.ItemA),
                    Escape(c.ItemB),
                    c.SampleCount.ToString(inv),
                    Num(c.PearsonR),
                    Num(c.PValue),
                }));
            }
        }
        sb.AppendLine();

        // ── 班次对比 ─────────────────────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionShift", "Shift comparison"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColShift", "Shift")),
            Escape(Loc.T("QaKpiTotal", "Total tested")),
            Escape(Loc.T("QaKpiOk", "OK")),
            Escape(Loc.T("QaKpiNg", "NG")),
            Escape(Loc.T("QaKpiYield", "Yield")),
        }));
        foreach (var g in report.Groups)
        {
            foreach (var row in g.Shifts.Rows)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    Escape(g.ModelName),
                    Escape(g.Standard),
                    Escape(g.VersionLabel),
                    Escape(row.ShiftKey),
                    row.Total.ToString(inv),
                    row.Ok.ToString(inv),
                    row.Ng.ToString(inv),
                    row.YieldPercent.ToString("0.0", inv),
                }));
            }
        }
        sb.AppendLine();

        // ── NG 原因 Pareto ───────────────────────────────────────────────────
        sb.AppendLine(Loc.T("QaSpcCsvSectionPareto", "NG reason Pareto"));
        sb.AppendLine(string.Join(",", new[]
        {
            Escape(Loc.T("QaModel", "Model")),
            Escape(Loc.T("QaStandard", "Standard")),
            Escape(Loc.T("QaSpcCsvColVersion", "Recipe version")),
            Escape(Loc.T("QaSpcCsvColReason", "Reason")),
            Escape(Loc.T("QaSpcCsvColCount", "Count")),
            Escape(Loc.T("QaSpcCsvColPercent", "Percent %")),
            Escape(Loc.T("QaSpcCsvColCumulative", "Cumulative %")),
        }));
        foreach (var g in report.Groups)
        {
            foreach (var p in g.NgReasons)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    Escape(g.ModelName),
                    Escape(g.Standard),
                    Escape(g.VersionLabel),
                    Escape(p.Key),
                    p.Count.ToString(inv),
                    p.Percent.ToString("0.0", inv),
                    p.CumulativePercent.ToString("0.0", inv),
                }));
            }
        }

        return sb.ToString();
    }

    /// <summary>一个测量项上的全部控制图（顺序固定：I / MR / X̄ / R / EWMA / CUSUM）。</summary>
    private static IEnumerable<SpcControlSeries> ControlSeries(SpcItemAnalysis item)
    {
        yield return item.Individual;
        yield return item.MovingRange;
        if (item.Xbar != null) yield return item.Xbar;
        if (item.Range != null) yield return item.Range;
        yield return item.Ewma;
        yield return item.Cusum;
    }

    /// <summary>
    /// CSV 数值格式化：空值写空串（不写 0，避免把「无规格限」看成「规格限=0」）。
    /// NaN / ±Infinity 同样写空串——下游拿到的应是「这一项算不出来」，
    /// 而不是 Excel 里的文本 "NaN"（会被当成有效极值参与后续计算）。
    /// </summary>
    private static string Num(double? value)
        => value.HasValue && double.IsFinite(value.Value)
            ? value.Value.ToString("0.######", CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>CSV 字段转义：含逗号/引号/换行时加引号并把引号翻倍。</summary>
    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        bool needsQuote = value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        if (!needsQuote) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
