using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OnlineTestSystem.Data.Services;

/// <summary>工艺卡上的本地化文案与步骤/指标名称，由界面层传入，数据层不依赖 WPF 资源。</summary>
public sealed record RecipeCraftCardTexts(
    string Title,
    string Model,
    string Line,
    string Voltage,
    string FlowUnit,
    string Step,
    string Enabled,
    string Time,
    string Hole,
    string Limits,
    string Caliber,
    string LabelSize,
    string ExportedAt,
    string Yes,
    string No,
    IReadOnlyDictionary<string, string> StepLabels,
    IReadOnlyDictionary<string, string> ItemLabels,
    string Standard = "Standard",
    string Frequency = "Frequency",
    string Supply = "Supply",
    string VoltageTolerance = "Voltage tolerance",
    string FrequencyTolerance = "Frequency tolerance",
    string Declared = "Declared values",
    string DeclaredInputPower = "Declared input power",
    string DeclaredSuctionPower = "Declared suction power",
    string DeclaredEfficiency = "Declared efficiency",
    string DeclaredTolerance = "Declared tolerance",
    string SupplyAuto = "Auto",
    string SupplyProgrammable = "Programmable",
    string SupplyRelay = "Relay");

/// <summary>
/// 单配方工艺卡：把步骤流程、孔板、分步限值与口径排版成一页可张贴/签字的确认单。
/// PDF 走 QuestPDF（与测试报告同一条链路），Excel 走 ClosedXML。
/// </summary>
public sealed class RecipeCraftCardGenerator
{
    private static readonly object FontLock = new();
    private static bool _fontInitialized;
    private static string _fontFamily = "Microsoft YaHei";

    public void GeneratePdf(VacuumModelSetting model, RecipeCraftCardTexts texts, string path)
    {
        EnsureFont();
        QuestPDF.Settings.License = LicenseType.Community;
        model.EnsureStepLimits();
        var rows = BuildRows(model, texts);

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(x => x.FontFamily(_fontFamily).FontSize(9));

                page.Header().Column(col =>
                {
                    col.Item().Text(texts.Title).FontSize(18).Bold();
                    col.Item().PaddingTop(5).Text(
                        $"{texts.Model}: {model.ModelName}    {texts.Line}: {model.LineNum}    {texts.Voltage}: {model.RotateVol:0.#} V    {texts.Frequency}: {model.RatedFrequencyHz:0.#} Hz");
                    col.Item().Text(StandardLine(model, texts));
                    col.Item().Text(SupplyLine(model, texts));
                    string? declared = DeclaredLine(model, texts);
                    if (declared != null) col.Item().Text(declared);
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Item().Text(FlowText(model, texts)).Bold();

                    col.Item().PaddingTop(8).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.ConstantColumn(24);
                            c.RelativeColumn(2);
                            c.ConstantColumn(34);
                            c.ConstantColumn(44);
                            c.ConstantColumn(44);
                            c.RelativeColumn(5);
                        });

                        table.Header(header =>
                        {
                            HeaderCell(header.Cell(), "#");
                            HeaderCell(header.Cell(), texts.Step);
                            HeaderCell(header.Cell(), texts.Enabled);
                            HeaderCell(header.Cell(), texts.Time);
                            HeaderCell(header.Cell(), texts.Hole);
                            HeaderCell(header.Cell(), texts.Limits);
                        });

                        int order = 1;
                        foreach (var row in rows)
                        {
                            BodyCell(table.Cell(), order++.ToString());
                            BodyCell(table.Cell(), row.Label);
                            BodyCell(table.Cell(), row.Enabled ? texts.Yes : texts.No);
                            BodyCell(table.Cell(), row.Time);
                            BodyCell(table.Cell(), row.Hole);
                            BodyCell(table.Cell(), row.Limits);
                        }
                    });

                    col.Item().PaddingTop(10).Text(
                        $"{texts.Caliber}: " +
                        $"{(model.LegacyDivideMaxHBy3 ? "÷3" : "—")} · " +
                        $"{texts.ItemLabels.GetValueOrDefault(JudgeItemKeys.InletPower, "P2")} " +
                        $"{model.DcVoltageThreshold:0.#} V × {model.DcSeriesMultiplier:0.##}");
                    col.Item().Text($"{texts.LabelSize}: {model.LabelWidthMm:0.#} × {model.LabelHeightMm:0.#} mm");
                });

                page.Footer().AlignRight().Text($"{texts.ExportedAt}: {DateTime.Now:yyyy-MM-dd HH:mm}");
            });
        }).GeneratePdf(path);
    }

    public void GenerateExcel(VacuumModelSetting model, RecipeCraftCardTexts texts, string path)
    {
        model.EnsureStepLimits();
        var rows = BuildRows(model, texts);

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("CraftCard");

        int r = 1;
        sheet.Cell(r, 1).Value = texts.Title;
        var titleRange = sheet.Range(r, 1, r, 6);
        titleRange.Merge();
        titleRange.Style.Font.Bold = true;
        titleRange.Style.Font.FontSize = 16;
        r++;

        sheet.Cell(r, 1).Value = $"{texts.Model}: {model.ModelName}";
        sheet.Cell(r, 3).Value = $"{texts.Line}: {model.LineNum}";
        sheet.Cell(r, 5).Value = $"{texts.Voltage}: {model.RotateVol:0.#} V";
        r++;

        sheet.Cell(r, 1).Value = $"{texts.Frequency}: {model.RatedFrequencyHz:0.#} Hz";
        sheet.Cell(r, 3).Value = StandardLine(model, texts);
        sheet.Cell(r, 5).Value = SupplyLine(model, texts);
        r++;

        string? declared = DeclaredLine(model, texts);
        if (declared != null)
        {
            sheet.Cell(r, 1).Value = declared;
            sheet.Range(r, 1, r, 6).Merge();
            r++;
        }

        sheet.Cell(r, 1).Value = FlowText(model, texts);
        sheet.Range(r, 1, r, 6).Merge();
        r += 2;

        string[] headers = { "#", texts.Step, texts.Enabled, texts.Time, texts.Hole, texts.Limits };
        for (int c = 0; c < headers.Length; c++)
            sheet.Cell(r, c + 1).Value = headers[c];

        var headerRange = sheet.Range(r, 1, r, headers.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#EFF2F7");
        r++;

        int order = 1;
        foreach (var row in rows)
        {
            sheet.Cell(r, 1).Value = order++;
            sheet.Cell(r, 2).Value = row.Label;
            sheet.Cell(r, 3).Value = row.Enabled ? texts.Yes : texts.No;
            sheet.Cell(r, 4).Value = row.Time;
            sheet.Cell(r, 5).Value = row.Hole;
            sheet.Cell(r, 6).Value = row.Limits;
            r++;
        }

        r++;
        sheet.Cell(r, 1).Value = $"{texts.Caliber}: {(model.LegacyDivideMaxHBy3 ? "÷3" : "—")}";
        sheet.Cell(r, 3).Value = $"{model.DcVoltageThreshold:0.#} V × {model.DcSeriesMultiplier:0.##}";
        r++;
        sheet.Cell(r, 1).Value = $"{texts.LabelSize}: {model.LabelWidthMm:0.#} × {model.LabelHeightMm:0.#} mm";
        r += 2;
        sheet.Cell(r, 1).Value = $"{texts.ExportedAt}: {DateTime.Now:yyyy-MM-dd HH:mm}";

        sheet.Columns().AdjustToContents();
        workbook.SaveAs(path);
    }

    private static IReadOnlyList<CraftRow> BuildRows(VacuumModelSetting model, RecipeCraftCardTexts texts)
    {
        var rows = new List<CraftRow>();
        foreach (string step in model.EffectiveStepOrder)
        {
            var limit = model.GetStepLimit(step);
            rows.Add(new CraftRow(
                texts.StepLabels.GetValueOrDefault(step, step),
                TestSteps.Duration(model, step).ToString(),
                step == TestSteps.Vac ? "—" : $"{TestSteps.HoleSize(model, step):0.##}",
                Enabled(model, step),
                LimitText(limit, texts)));
        }
        return rows;
    }

    private static bool Enabled(VacuumModelSetting model, string step) => step switch
    {
        TestSteps.Open => model.EnableOpenTest,
        TestSteps.Eta1 => model.EnableEta1Test,
        TestSteps.Eta2 => model.EnableEta2Test,
        TestSteps.Eta3 => model.EnableEta3Test,
        _ => model.EnableVacTest
    };

    private static string LimitText(ModelStepLimit limit, RecipeCraftCardTexts texts)
    {
        var parts = new List<string>();
        AddLimit(parts, texts, limit.PowerLo, limit.PowerHi, limit, JudgeItemKeys.Power);
        AddLimit(parts, texts, limit.CurLo, limit.CurHi, limit, JudgeItemKeys.Current);
        AddLimit(parts, texts, limit.QLo, limit.QHi, limit, JudgeItemKeys.Flow);
        AddLimit(parts, texts, limit.VacLo, limit.VacHi, limit, JudgeItemKeys.Vacuum);
        AddLimit(parts, texts, limit.P2Lo, limit.P2Hi, limit, JudgeItemKeys.InletPower);
        AddLimit(parts, texts, limit.EfficLo, limit.EfficHi, limit, JudgeItemKeys.InletEfficiency);
        return parts.Count == 0 ? "—" : string.Join(" | ", parts);
    }

    private static void AddLimit(
        List<string> parts,
        RecipeCraftCardTexts texts,
        double lo,
        double hi,
        ModelStepLimit limit,
        string itemKey)
    {
        if (!limit.IsJudged(itemKey)) return;
        string label = texts.ItemLabels.GetValueOrDefault(itemKey, itemKey);
        parts.Add($"{label} {lo:0.##}~{hi:0.##}");
    }

    /// <summary>适用标准（方法名）与风量单位：现场按工艺卡核对测试口径。</summary>
    private static string StandardLine(VacuumModelSetting model, RecipeCraftCardTexts texts)
        => $"{texts.Standard}: {TestStandardCatalog.Get(model.Standard).MethodName}    " +
           $"{texts.FlowUnit}: {FlowUnitConverter.Label(model.FlowUnit)}";

    /// <summary>供电方式与电压/频率容差。</summary>
    private static string SupplyLine(VacuumModelSetting model, RecipeCraftCardTexts texts)
    {
        string mode = model.SupplyMode switch
        {
            SupplyMode.Programmable => texts.SupplyProgrammable,
            SupplyMode.Relay => texts.SupplyRelay,
            _ => texts.SupplyAuto
        };
        return $"{texts.Supply}: {mode}    " +
               $"{texts.VoltageTolerance}: ±{model.VoltageTolerancePct:0.##}%    " +
               $"{texts.FrequencyTolerance}: ±{model.FrequencyTolerancePct:0.##}%";
    }

    /// <summary>欧标生态设计申报值；未配置任何申报值时返回 null（工艺卡不出该行）。</summary>
    private static string? DeclaredLine(VacuumModelSetting model, RecipeCraftCardTexts texts)
    {
        var parts = new List<string>();
        if (model.DeclaredInputPowerW > 0)
            parts.Add($"{texts.DeclaredInputPower} {model.DeclaredInputPowerW:0.##} W");
        if (model.DeclaredSuctionPowerW > 0)
            parts.Add($"{texts.DeclaredSuctionPower} {model.DeclaredSuctionPowerW:0.##} W");
        if (model.DeclaredEfficiencyPct > 0)
            parts.Add($"{texts.DeclaredEfficiency} {model.DeclaredEfficiencyPct:0.##} %");
        if (parts.Count == 0) return null;

        string line = $"{texts.Declared}: {string.Join(" · ", parts)}";
        if (model.DeclaredVerificationTolerancePct > 0)
            line += $"    {texts.DeclaredTolerance}: ±{model.DeclaredVerificationTolerancePct:0.##}%";
        return line;
    }

    private static string FlowText(VacuumModelSetting model, RecipeCraftCardTexts texts)
        => string.Join(" → ", model.EffectiveStepOrder.Select(step =>
        {
            string label = texts.StepLabels.GetValueOrDefault(step, step);
            return Enabled(model, step) ? label : $"[{label}]";
        }));

    private static void HeaderCell(IContainer container, string text)
        => container.Background(Colors.Grey.Lighten3)
            .BorderBottom(0.6f).BorderColor(Colors.Grey.Darken1)
            .PaddingVertical(5).PaddingHorizontal(4)
            .DefaultTextStyle(x => x.Bold().FontSize(8.5f))
            .Text(text);

    private static void BodyCell(IContainer container, string text)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(5).PaddingHorizontal(4)
            .Text(text);

    private static void EnsureFont()
    {
        if (_fontInitialized) return;
        lock (FontLock)
        {
            if (_fontInitialized) return;
            _fontInitialized = true;

            var candidates = new (string File, string Family)[]
            {
                (@"C:\Windows\Fonts\msyh.ttc", "Microsoft YaHei"),
                (@"C:\Windows\Fonts\msyhbd.ttc", "Microsoft YaHei"),
                (@"C:\Windows\Fonts\simhei.ttf", "SimHei"),
                (@"C:\Windows\Fonts\simsun.ttc", "SimSun")
            };

            foreach (var (file, family) in candidates)
            {
                if (!File.Exists(file)) continue;
                try
                {
                    using var stream = File.OpenRead(file);
                    FontManager.RegisterFont(stream);
                }
                catch
                {
                    // TTC 注册失败不阻断，按家族名仍可被系统解析
                }
                _fontFamily = family;
                return;
            }
        }
    }

    private sealed record CraftRow(string Label, string Time, string Hole, bool Enabled, string Limits);
}
