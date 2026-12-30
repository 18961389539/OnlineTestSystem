using System.Globalization;
using OnlineTestSystem.Core.Models;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 单台测试报告 PDF（A4）。使用 QuestPDF，不依赖 Office/COM，
/// 产线机没有装 Excel 也能出报告。
/// </summary>
public sealed class PdfReportGenerator
{
    private static readonly object FontLock = new();
    private static bool _fontInitialized;
    private static string _fontFamily = "Microsoft YaHei";

    public string Generate(TestReportData data, ReportTexts texts, string outputPath)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        EnsureFont();

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(16, Unit.Millimetre);
                page.DefaultTextStyle(style => style.FontFamily(_fontFamily).FontSize(9));

                page.Header().Element(x => ComposeHeader(x, data, texts));
                page.Content().Element(x => ComposeContent(x, data, texts));
                page.Footer().Element(x => ComposeFooter(x, data, texts));
            });
        }).GeneratePdf(outputPath);

        return outputPath;
    }

    private static void ComposeHeader(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.PaddingBottom(10).BorderBottom(1.2f).BorderColor(Colors.Grey.Darken2).Row(row =>
        {
            row.RelativeItem().Column(column =>
            {
                column.Item().Text(texts.Title).FontSize(17).Bold();
                column.Item().PaddingTop(3).Text($"{texts.ReportNo} {data.ReportNo}")
                    .FontSize(9).FontColor(Colors.Grey.Darken1);
            });

            row.ConstantItem(96).AlignRight().AlignMiddle().Element(box =>
            {
                bool reportPass = data.Verdict == null
                    ? data.IsOk
                    : string.Equals(data.Verdict.Verdict, nameof(TestVerdict.Passed), StringComparison.Ordinal);
                string reportLabel = data.Verdict?.Label ?? (data.IsOk ? texts.Pass : texts.Fail);
                box.Background(reportPass ? Colors.Green.Lighten4 : Colors.Red.Lighten4)
                    .Border(0.8f)
                    .BorderColor(reportPass ? Colors.Green.Darken2 : Colors.Red.Darken2)
                    .PaddingVertical(6)
                    .AlignCenter()
                    .Text(reportLabel)
                    .FontSize(16).Bold()
                    .FontColor(reportPass ? Colors.Green.Darken3 : Colors.Red.Darken3);
            });
        });
    }

    private static void ComposeContent(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.PaddingVertical(8).Column(column =>
        {
            column.Spacing(10);

            column.Item().Element(x => Section(x, texts.ProductInfo, body => InfoTable(body, data, texts)));
            column.Item().Element(x => Section(x, texts.TestConditions, body => ConditionTable(body, data, texts)));
            if (data.Environment != null && !string.IsNullOrWhiteSpace(data.Environment.Summary))
                column.Item().Element(x => EnvironmentBlock(x, data.Environment, texts));
            column.Item().Element(x => Section(x, texts.Measurements, body => MeasurementTable(body, data, texts)));
            if (data.HasDeclaredValues)
                column.Item().Element(x => Section(x, texts.DeclaredTitle, body => DeclaredTable(body, data, texts)));
            column.Item().Element(x => Section(x, texts.Conclusion, body => ConclusionBlock(body, data, texts)));
            column.Item().Element(x => Section(x, texts.Remarks, body => RemarksBox(body)));
            column.Item().Element(x => Section(x, texts.Signature, body => SignatureBlock(body, texts)));
        });
    }

    private static void Section(IContainer container, string title, Action<IContainer> body)
    {
        container.Column(column =>
        {
            column.Item().PaddingBottom(4).Text(title).FontSize(10.5f).Bold();
            column.Item().Element(body);
        });
    }

    private static void InfoTable(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.ConstantColumn(62);
                columns.RelativeColumn(3);
                columns.ConstantColumn(62);
                columns.RelativeColumn(3);
            });

            void Pair(string label, string value)
            {
                table.Cell().Element(LabelCell).Text(label);
                table.Cell().Element(ValueCell).Text(value);
            }

            Pair(texts.Sn, data.Sn);
            Pair(texts.Model, data.ModelName);
            Pair(texts.Line, data.LineNum.ToString(CultureInfo.InvariantCulture));
            Pair(texts.TestTime, data.TestTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            Pair(texts.Calibration, data.CalibrationProfile ?? "—");
            if (data.IsBatteryProduct)
                Pair(texts.BatteryProduct, texts.BatteryProductYes);
            string? ratedVoltage = FormatRatedVoltage(data);
            if (!string.IsNullOrWhiteSpace(ratedVoltage))
                Pair(texts.RatedVoltage, ratedVoltage);
            if (!string.IsNullOrWhiteSpace(data.Standard))
            {
                string standard = string.IsNullOrWhiteSpace(data.StandardMethod)
                    ? data.Standard
                    : $"{data.Standard} · {data.StandardMethod}";
                Pair(texts.Standard, standard);
            }
            if (!string.IsNullOrWhiteSpace(data.SupplySummary))
                Pair(texts.Supply, data.SupplySummary);
            Pair(texts.Result, data.Result);
            if (data.Verdict != null)
                Pair(texts.Verdict, data.Verdict.Summary);
        });
    }

    /// <summary>额定电压展示：配置了范围时写成“220–240 V (230 V)”，单值写成“220 V”。</summary>
    private static string? FormatRatedVoltage(TestReportData data)
    {
        if (data.RatedVoltageMin is > 0 && data.RatedVoltageMax is > 0
            && data.RatedVoltageMax >= data.RatedVoltageMin)
        {
            string range = $"{data.RatedVoltageMin.Value:0.##}–{data.RatedVoltageMax.Value:0.##} V";
            return data.TestVoltage is > 0
                ? $"{range} ({data.TestVoltage.Value:0.##} V)"
                : range;
        }

        return data.TestVoltage is > 0 ? $"{data.TestVoltage.Value:0.##} V" : null;
    }

    private static void ConditionTable(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn();
                columns.RelativeColumn();
                columns.RelativeColumn();
            });

            table.Cell().Element(LabelCell).Text(texts.Temperature);
            table.Cell().Element(LabelCell).Text(texts.Humidity);
            table.Cell().Element(LabelCell).Text(texts.Pressure);

            table.Cell().Element(ValueCell).Text(Format(data.EnvTempC, "0.0", "°C"));
            table.Cell().Element(ValueCell).Text(Format(data.EnvHumiRh, "0.0", "%RH"));
            table.Cell().Element(ValueCell).Text(Format(data.EnvPressureKpa, "0.0", "kPa"));
        });
    }

    /// <summary>
    /// 环境数据质量条：默认值参与计算时用警示色明确标出原始值/使用值/替代原因，
    /// 防止报告读者把默认环境值当实测值。
    /// </summary>
    private static void EnvironmentBlock(IContainer container, ReportEnvironmentInfo env, ReportTexts texts)
    {
        if (env.UsesFallback)
        {
            container.Background(Colors.Orange.Lighten4)
                .Border(0.8f).BorderColor(Colors.Orange.Darken2)
                .Padding(6)
                .Text($"{texts.EnvironmentData}: {env.Summary}")
                .FontSize(8).FontColor(Colors.Orange.Darken3);
        }
        else
        {
            container.Background(Colors.Grey.Lighten4)
                .Padding(6)
                .Text($"{texts.EnvironmentData}: {env.Summary}")
                .FontSize(8).FontColor(Colors.Grey.Darken2);
        }
    }

    private static void MeasurementTable(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.Column(column =>
        {
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(3.2f);
                    columns.RelativeColumn(2f);
                    columns.RelativeColumn(1.2f);
                    columns.RelativeColumn(2.2f);
                    columns.RelativeColumn(1.6f);
                });

                table.Header(header =>
                {
                    header.Cell().Element(HeaderCell).Text(texts.Item);
                    header.Cell().Element(HeaderCell).AlignRight().Text(texts.Value);
                    header.Cell().Element(HeaderCell).AlignCenter().Text(texts.Unit);
                    header.Cell().Element(HeaderCell).AlignCenter().Text(texts.Limits);
                    header.Cell().Element(HeaderCell).AlignCenter().Text(texts.Judgement);
                });

                foreach (var row in data.Rows)
                {
                    table.Cell().Element(BodyCell).Text(row.Label);
                    table.Cell().Element(BodyCell).AlignRight().Text(row.Value);
                    table.Cell().Element(BodyCell).AlignCenter().Text(row.Unit);
                    table.Cell().Element(BodyCell).AlignCenter().Text(row.RangeText);

                    var measurementStatus = row.Measurement?.Status ?? MeasurementStatus.Measured;
                    string judge = measurementStatus switch
                    {
                        MeasurementStatus.Invalid => texts.VerdictInvalid,
                        MeasurementStatus.Error => texts.VerdictEquipmentError,
                        MeasurementStatus.Skipped => texts.NotJudged,
                        MeasurementStatus.Untested => texts.NotJudged,
                        _ => row.Status switch
                        {
                            JudgementStatus.Ok => texts.Pass,
                            JudgementStatus.Ng => texts.Fail,
                            _ => texts.NotJudged
                        }
                    };
                    var color = measurementStatus switch
                    {
                        MeasurementStatus.Invalid => Colors.Orange.Darken2,
                        MeasurementStatus.Error => Colors.Red.Darken2,
                        _ => row.Status switch
                        {
                            JudgementStatus.Ok => Colors.Green.Darken3,
                            JudgementStatus.Ng => Colors.Red.Darken2,
                            _ => Colors.Grey.Darken1
                        }
                    };
                    table.Cell().Element(BodyCell).AlignCenter().Text(judge).Bold().FontColor(color);
                }
            });

            column.Item().PaddingTop(5).Text(texts.SpecNote)
                .FontSize(7.5f).FontColor(Colors.Grey.Darken1);
        });
    }

    private static void DeclaredTable(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.Column(column =>
        {
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(2.4f);
                    columns.RelativeColumn(1.4f);
                    columns.RelativeColumn(1.4f);
                    columns.RelativeColumn(2f);
                    columns.RelativeColumn(1f);
                });

                table.Header(header =>
                {
                    header.Cell().Element(HeaderCell).Text(texts.Item);
                    header.Cell().Element(HeaderCell).AlignRight().Text(texts.DeclaredMeasured);
                    header.Cell().Element(HeaderCell).AlignRight().Text(texts.DeclaredValue);
                    header.Cell().Element(HeaderCell).AlignCenter().Text(texts.DeclaredAllowed);
                    header.Cell().Element(HeaderCell).AlignCenter().Text(texts.Result);
                });

                foreach (var row in data.DeclaredRows ?? Array.Empty<ReportDeclaredRow>())
                {
                    table.Cell().Element(BodyCell).Text(texts.DeclaredLabel(row.Key));
                    table.Cell().Element(BodyCell).AlignRight().Text(row.Measured);
                    table.Cell().Element(BodyCell).AlignRight().Text(row.Declared);
                    table.Cell().Element(BodyCell).AlignCenter().Text(row.Allowed);
                    table.Cell().Element(BodyCell).AlignCenter().Text(row.Passed ? texts.DeclaredOk : texts.DeclaredFail)
                        .Bold().FontColor(row.Passed ? Colors.Green.Darken3 : Colors.Red.Darken2);
                }
            });

            if (data.DeclaredInJudgement)
            {
                column.Item().PaddingTop(4).Text(texts.DeclaredInJudgementNote)
                    .FontSize(7.5f).FontColor(Colors.Grey.Darken1);
            }
        });
    }

    private static void ConclusionBlock(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.Background(Colors.Grey.Lighten4).Padding(8).Column(column =>
        {
            string resultText = data.Verdict?.Label ?? data.Result;
            column.Item().Text($"{texts.Result}: {resultText}").FontSize(10).Bold();
            bool isPassedOrFailed = data.Verdict == null
                                     || data.Verdict.Verdict is nameof(TestVerdict.Passed) or nameof(TestVerdict.Failed);
            if (data.Verdict != null && !isPassedOrFailed)
            {
                column.Item().PaddingTop(2).Text(data.Verdict.Summary).FontSize(8.5f);
            }
            else if (data.NgItems.Count == 0)
            {
                column.Item().PaddingTop(2).Text(texts.NoNg).FontSize(8.5f);
            }
            else
            {
                column.Item().PaddingTop(2).Text(texts.NgPrefix + string.Join("; ", data.NgItems)).FontSize(8.5f);
            }
        });
    }

    private static void RemarksBox(IContainer container)
    {
        container.Border(0.5f).BorderColor(Colors.Grey.Lighten1)
            .MinHeight(52).Padding(6)
            .Text(" ").FontSize(8);
    }

    private static void SignatureBlock(IContainer container, ReportTexts texts)
    {
        container.Row(row =>
        {
            foreach (var label in new[] { texts.Operator, texts.Inspector, texts.Approver })
            {
                row.RelativeItem().PaddingRight(14).Column(column =>
                {
                    column.Item().Height(34);
                    column.Item().BorderTop(0.7f).BorderColor(Colors.Grey.Darken1).PaddingTop(3)
                        .Text(label).FontSize(8).FontColor(Colors.Grey.Darken2);
                    column.Item().PaddingTop(2).Text($"{texts.Date}: ____-__-__").FontSize(7.5f)
                        .FontColor(Colors.Grey.Darken1);
                });
            }
        });
    }

    private static void ComposeFooter(IContainer container, TestReportData data, ReportTexts texts)
    {
        container.BorderTop(0.6f).BorderColor(Colors.Grey.Lighten1).PaddingTop(4).Row(row =>
        {
            string version = string.IsNullOrWhiteSpace(data.SoftwareVersion)
                ? string.Empty
                : $"  ·  v{data.SoftwareVersion}";

            row.RelativeItem().Text($"{texts.GeneratedBy} {data.GeneratedAt:yyyy-MM-dd HH:mm}{version}")
                .FontSize(7.5f).FontColor(Colors.Grey.Darken1);

            row.ConstantItem(110).AlignRight().Text(text =>
            {
                text.DefaultTextStyle(x => x.FontSize(7.5f).FontColor(Colors.Grey.Darken1));
                text.Span(texts.Page);
                text.CurrentPageNumber();
                text.Span(" / ");
                text.TotalPages();
                text.Span(texts.PageSuffix);
            });
        });
    }

    private static string Format(double? value, string format, string unit)
        => value.HasValue ? $"{value.Value.ToString(format, CultureInfo.InvariantCulture)} {unit}" : "—";

    private static IContainer LabelCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(4).PaddingRight(4)
            .DefaultTextStyle(x => x.FontColor(Colors.Grey.Darken2));

    private static IContainer ValueCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(4).PaddingRight(4);

    private static IContainer HeaderCell(IContainer container)
        => container.Background(Colors.Grey.Lighten3)
            .BorderBottom(0.6f).BorderColor(Colors.Grey.Darken1)
            .PaddingVertical(5).PaddingHorizontal(4)
            .DefaultTextStyle(x => x.Bold().FontSize(8.5f));

    private static IContainer BodyCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(5).PaddingHorizontal(4);

    /// <summary>
    /// 选一个系统里确实存在的中文字体：QuestPDF 默认字体没有汉字，
    /// 直接用它会导致整份报告变成方框。优先雅黑，其次黑体/宋体。
    /// </summary>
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

                // TTC 字体集合注册可能失败，但字体本身已安装，按家族名仍可被系统解析；
                // 因此注册失败不阻断，继续用家族名。
                try
                {
                    using var stream = File.OpenRead(file);
                    FontManager.RegisterFont(stream);
                }
                catch
                {
                    // ignored
                }

                _fontFamily = family;
                return;
            }
        }
    }
}
