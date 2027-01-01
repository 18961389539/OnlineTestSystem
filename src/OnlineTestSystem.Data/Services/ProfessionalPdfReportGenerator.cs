using System.Globalization;
using OnlineTestSystem.Core.Models;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 专业测试报告 PDF 生成器（A4）。七类模板共用一套页面骨架：
/// 公司抬头 / 报告信息 / 设备与仪器 / 标定 / 条件 / 产品 / 步骤判定 / 原始曲线 / 结论 / 签署。
/// 模板只控制章节取舍与强调区，避免七套排版各自漂移。
/// </summary>
public sealed class ProfessionalPdfReportGenerator
{
    private static readonly object FontLock = new();
    private static bool _fontInitialized;
    private static string _fontFamily = "Microsoft YaHei";

    private static readonly string[] LogoExtensions = { ".png", ".jpg", ".jpeg", ".bmp" };

    public string Generate(
        ProfessionalReportData data,
        ReportTexts texts,
        ProfessionalReportLabels labels,
        string outputPath)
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
                page.Margin(15, Unit.Millimetre);
                page.DefaultTextStyle(style => style.FontFamily(_fontFamily).FontSize(9));

                page.Header().Element(x => ComposeHeader(x, data, labels));
                page.Content().Element(x => ComposeContent(x, data, texts, labels));
                page.Footer().Element(x => ComposeFooter(x, data, texts, labels));
            });
        }).GeneratePdf(outputPath);

        return outputPath;
    }

    private static void ComposeHeader(IContainer container, ProfessionalReportData data, ProfessionalReportLabels labels)
    {
        container.PaddingBottom(8).BorderBottom(1.2f).BorderColor(Colors.Grey.Darken2).Row(row =>
        {
            row.Spacing(10);

            string? logo = ResolveLogoPath(data.Station.LogoPath);
            if (logo != null)
            {
                row.ConstantItem(72).Height(34).AlignMiddle().Image(logo).FitArea();
            }

            row.RelativeItem().Column(column =>
            {
                column.Item().Text(string.IsNullOrWhiteSpace(data.Station.CompanyName)
                        ? labels.TitleFor(data.TemplateKind)
                        : data.Station.CompanyName)
                    .FontSize(14).Bold();
                column.Item().PaddingTop(2).Text(labels.TitleFor(data.TemplateKind))
                    .FontSize(15).Bold().FontColor(Colors.Blue.Darken3);
                column.Item().PaddingTop(2).Text($"{labels.ReportNo} {data.ReportNo}")
                    .FontSize(9).FontColor(Colors.Grey.Darken1);
                column.Item().Text($"{labels.TemplateVersion} {data.TemplateVersion}")
                    .FontSize(8).FontColor(Colors.Grey.Darken1);
            });

            row.ConstantItem(96).AlignRight().AlignMiddle().Element(box =>
            {
                box.Background(data.IsPass ? Colors.Green.Lighten4 : Colors.Red.Lighten4)
                    .Border(0.8f)
                    .BorderColor(data.IsPass ? Colors.Green.Darken2 : Colors.Red.Darken2)
                    .PaddingVertical(6)
                    .AlignCenter()
                    .Text(data.IsPass ? "OK" : "NG")
                    .FontSize(16).Bold()
                    .FontColor(data.IsPass ? Colors.Green.Darken3 : Colors.Red.Darken3);
            });
        });
    }

    private static void ComposeContent(
        IContainer container,
        ProfessionalReportData data,
        ReportTexts texts,
        ProfessionalReportLabels labels)
    {
        container.PaddingVertical(7).Column(column =>
        {
            column.Spacing(9);

            column.Item().Element(x => Section(x, labels.SectionReportInfo, body => ReportInfoTable(body, data, labels)));
            column.Item().Element(x => Section(x, labels.SectionCompany, body => CompanyTable(body, data, labels)));
            if (data.Instruments.Count > 0)
                column.Item().Element(x => Section(x, labels.SectionInstruments, body => InstrumentTable(body, data, labels)));
            column.Item().Element(x => Section(x, labels.SectionConditions, body => ConditionSection(body, data, labels)));
            column.Item().Element(x => Section(x, labels.SectionCalibration, body => CalibrationSection(body, data, labels)));

            if (data.BatchSummary != null)
                column.Item().Element(x => Section(x, labels.SectionBatch, body => BatchSection(body, data.BatchSummary, labels)));

            if (data.Statistics != null)
                column.Item().Element(x => Section(x, labels.SectionStatistics, body => StatisticsSection(body, data.Statistics, labels)));

            if (data.Products.Count > 0)
                column.Item().Element(x => Section(x, labels.SectionProduct, body => ProductSection(body, data, labels)));

            if (data.StepResults.Count > 0)
                column.Item().Element(x => Section(x, labels.SectionSteps, body => StepSection(body, data.StepResults, labels)));

            if (data.HasSamples)
                column.Item().Element(x => Section(x, labels.SectionCurve, body => CurveSection(body, data.SamplePoints, labels)));

            if (data.AcceptanceRows is { Count: > 0 })
                column.Item().Element(x => Section(x, labels.SectionAcceptance, body => AcceptanceSection(body, data.AcceptanceRows, labels)));

            column.Item().Element(x => Section(x, labels.SectionConclusion, body => ConclusionSection(body, data, texts, labels)));
            column.Item().Element(x => Section(x, labels.SectionRemarks, body => RemarksBox(body, data.Remarks)));
            column.Item().Element(x => Section(x, labels.SectionSignature, body => SignatureSection(body, data, labels)));
        });
    }

    private static void Section(IContainer container, string title, Action<IContainer> body)
    {
        container.Column(column =>
        {
            column.Item().PaddingBottom(4).Row(row =>
            {
                row.RelativeItem().Text(title).FontSize(10.5f).Bold().FontColor(Colors.Blue.Darken3);
                row.ConstantItem(60).AlignRight().LineHorizontal(0.6f).LineColor(Colors.Blue.Lighten2);
            });
            column.Item().Element(body);
        });
    }

    private static void ReportInfoTable(IContainer container, ProfessionalReportData data, ProfessionalReportLabels labels)
    {
        KeyValueTable(container, new (string, string)[]
        {
            (labels.ReportNo, data.ReportNo),
            (labels.Template, labels.TitleFor(data.TemplateKind)),
            (labels.TemplateVersion, data.TemplateVersion),
            (labels.Status, labels.StatusFor(data.Status)),
            (labels.GeneratedAt, data.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            (labels.GeneratedBy, data.GeneratedBy),
            (labels.Operator, data.OperatorName),
            (labels.Reviewer, string.IsNullOrWhiteSpace(data.ReviewerName) ? labels.Remaining : data.ReviewerName),
            (labels.Customer, string.IsNullOrWhiteSpace(data.CustomerName) ? labels.Remaining : data.CustomerName!),
            (labels.Project, string.IsNullOrWhiteSpace(data.ProjectName) ? labels.Remaining : data.ProjectName!),
            (labels.BatchNo, string.IsNullOrWhiteSpace(data.BatchNo) ? labels.Remaining : data.BatchNo!)
        });
    }

    private static void CompanyTable(IContainer container, ProfessionalReportData data, ProfessionalReportLabels labels)
    {
        var station = data.Station;
        KeyValueTable(container, new (string, string)[]
        {
            (labels.CompanyName, OrDash(station.CompanyName, labels)),
            (labels.Address, OrDash(station.CompanyAddress, labels)),
            (labels.Contact, OrDash(station.CompanyContact, labels)),
            (labels.DeviceCode, OrDash(station.DeviceCode, labels)),
            (labels.StationCode, OrDash(station.StationCode, labels)),
            (labels.LineCode, OrDash(station.LineCode, labels)),
            (labels.Standard, OrDash(station.StandardName, labels)),
            (labels.StandardVersion, OrDash(station.StandardVersion, labels)),
            (labels.MethodNumber, OrDash(station.MethodNumber, labels))
        });
    }

    private static void InstrumentTable(
        IContainer container,
        ProfessionalReportData data,
        ProfessionalReportLabels labels)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(1.4f);
                columns.RelativeColumn(1.8f);
                columns.RelativeColumn(1.8f);
                columns.RelativeColumn(1.6f);
                columns.RelativeColumn(1.2f);
            });

            table.Header(header =>
            {
                header.Cell().Element(HeaderCell).Text(labels.Instrument);
                header.Cell().Element(HeaderCell).Text(labels.Model);
                header.Cell().Element(HeaderCell).Text(labels.SerialNumber);
                header.Cell().Element(HeaderCell).Text(labels.CertificateNo);
                header.Cell().Element(HeaderCell).Text(labels.ValidUntil);
            });

            foreach (var item in data.Instruments)
            {
                table.Cell().Element(BodyCell).Text(item.Name);
                table.Cell().Element(BodyCell).Text(OrDash(item.Model, labels));
                table.Cell().Element(BodyCell).Text(OrDash(item.SerialNumber, labels));
                table.Cell().Element(BodyCell).Text(OrDash(item.CalibrationCertificateNo, labels));
                table.Cell().Element(BodyCell).Text(item.CalibrationValidUntil?.ToString("yyyy-MM-dd") ?? labels.Remaining);
            }
        });
    }

    private static void ConditionSection(IContainer container, ProfessionalReportData data, ProfessionalReportLabels labels)
    {
        var env = data.Environment;
        var supply = data.Supply;

        container.Column(column =>
        {
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                });

                table.Cell().Element(LabelCell).Text(labels.Temperature);
                table.Cell().Element(LabelCell).Text(labels.Humidity);
                table.Cell().Element(LabelCell).Text(labels.Pressure);
                table.Cell().Element(LabelCell).Text(labels.EnvironmentSource);

                table.Cell().Element(ValueCell).Text(Format(env.TemperatureC, "0.0", "°C"));
                table.Cell().Element(ValueCell).Text(Format(env.HumidityRh, "0.0", "%RH"));
                table.Cell().Element(ValueCell).Text(Format(env.PressureKpa, "0.0", "kPa"));
                table.Cell().Element(ValueCell).Text(
                    string.IsNullOrWhiteSpace(env.Source) ? OrDash(env.Quality, labels) : $"{env.Source} / {env.Quality}");
            });

            column.Item().PaddingTop(6).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                });

                table.Cell().Element(LabelCell).Text(labels.SupplyDevice);
                table.Cell().Element(LabelCell).Text(labels.SetVoltage);
                table.Cell().Element(LabelCell).Text(labels.SetFrequency);
                table.Cell().Element(LabelCell).Text(labels.BatterySubstitute);

                table.Cell().Element(ValueCell).Text(OrDash(supply.Device, labels));
                table.Cell().Element(ValueCell).Text(Format(supply.SetVoltageV, "0.##", "V"));
                table.Cell().Element(ValueCell).Text(Format(supply.SetFrequencyHz, "0.##", "Hz"));
                table.Cell().Element(ValueCell).Text(supply.BatterySubstitute ? "Yes" : "No");

                table.Cell().Element(LabelCell).Text(labels.MeasuredVoltage);
                table.Cell().Element(LabelCell).Text(labels.MeasuredFrequency);
                table.Cell().Element(LabelCell).Text(labels.MaxVoltageDeviation);
                table.Cell().Element(LabelCell).Text(labels.MaxFrequencyDeviation);

                table.Cell().Element(ValueCell).Text(Format(supply.MeasuredVoltageV, "0.##", "V"));
                table.Cell().Element(ValueCell).Text(Format(supply.MeasuredFrequencyHz, "0.##", "Hz"));
                table.Cell().Element(ValueCell).Text(Format(supply.MaxVoltageDeviationPct, "0.##", "%"));
                table.Cell().Element(ValueCell).Text(Format(supply.MaxFrequencyDeviationPct, "0.##", "%"));
            });
        });
    }

    private static void CalibrationSection(IContainer container, ProfessionalReportData data, ProfessionalReportLabels labels)
    {
        var calibration = data.Calibration;
        container.Column(column =>
        {
            KeyValueTable(column.Item(), new (string, string)[]
            {
                (labels.Profile, OrDash(calibration.ProfileKey, labels)),
                (labels.CertificateNo, OrDash(calibration.CertificateNo, labels)),
                (labels.CalibratedAt, calibration.CalibratedAt?.ToString("yyyy-MM-dd") ?? labels.Remaining),
                (labels.ValidUntil, calibration.ValidUntil?.ToString("yyyy-MM-dd") ?? labels.Remaining),
                (labels.Laboratory, OrDash(calibration.Laboratory, labels)),
                (labels.StandardDevice, OrDash(calibration.StandardDeviceModel, labels)),
                (labels.SerialNumber, OrDash(calibration.StandardDeviceSerialNumber, labels)),
                (labels.Uncertainty, Format(calibration.UncertaintyPct, "0.##", "%"))
            });

            column.Item().PaddingTop(6).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                    columns.RelativeColumn();
                });

                void Pair(string name, double value)
                {
                    table.Cell().Element(LabelCell).Text(name);
                    table.Cell().Element(ValueCell).Text(value.ToString("0.#####", CultureInfo.InvariantCulture));
                }

                Pair("KP2", calibration.KP2);
                Pair("KEta", calibration.KEta);
                Pair("KOpenQ", calibration.KOpenQ);
                Pair("KOpenCur", calibration.KOpenCur);
                Pair("KOpenPow", calibration.KOpenPow);
                Pair("KShutH", calibration.KShutH);
                Pair("KRpm", calibration.KRpm);
                Pair("Std. voltage", calibration.StandardVoltage);
            });
        });
    }

    private static void BatchSection(IContainer container, ReportBatchSummary batch, ProfessionalReportLabels labels)
    {
        container.Column(column =>
        {
            KeyValueTable(column.Item(), new (string, string)[]
            {
                (labels.BatchTotal, batch.TotalCount.ToString(CultureInfo.InvariantCulture)),
                (labels.BatchPass, batch.PassCount.ToString(CultureInfo.InvariantCulture)),
                (labels.BatchFail, batch.FailCount.ToString(CultureInfo.InvariantCulture)),
                (labels.BatchYield, $"{batch.YieldPercent:0.##} %"),
                (labels.BatchNo, OrDash(batch.BatchNo, labels)),
                (labels.Model, OrDash(batch.ModelName, labels)),
                (labels.GeneratedAt, $"{batch.From:yyyy-MM-dd} ~ {batch.To:yyyy-MM-dd}")
            });

            column.Item().PaddingTop(6).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(1.6f);
                    columns.RelativeColumn(1.5f);
                    columns.RelativeColumn(1.8f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1.2f);
                    columns.RelativeColumn(1.6f);
                });

                table.Header(header =>
                {
                    header.Cell().Element(HeaderCell).Text("SN");
                    header.Cell().Element(HeaderCell).Text(labels.Model);
                    header.Cell().Element(HeaderCell).Text(labels.GeneratedAt);
                    header.Cell().Element(HeaderCell).Text(labels.AcceptanceResult);
                    header.Cell().Element(HeaderCell).Text(labels.Operator);
                    header.Cell().Element(HeaderCell).Text(labels.Reason);
                });

                foreach (var record in batch.Records)
                {
                    table.Cell().Element(BodyCell).Text(record.Sn);
                    table.Cell().Element(BodyCell).Text(record.ModelName);
                    table.Cell().Element(BodyCell).Text(record.TestTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(record.Result);
                    table.Cell().Element(BodyCell).Text(OrDash(record.OperatorName, labels));
                    table.Cell().Element(BodyCell).Text(OrDash(record.NgSummary, labels));
                }
            });
        });
    }

    private static void StatisticsSection(
        IContainer container,
        ReportStatisticsSummary statistics,
        ProfessionalReportLabels labels)
    {
        container.Column(column =>
        {
            KeyValueTable(column.Item(), new (string, string)[]
            {
                (labels.SerialNumber, OrDash(statistics.StandardSampleSn, labels)),
                (labels.Model, OrDash(statistics.ModelName, labels)),
                (labels.StatisticsN, statistics.RecordCount.ToString(CultureInfo.InvariantCulture)),
                (labels.GeneratedAt, $"{statistics.From:yyyy-MM-dd} ~ {statistics.To:yyyy-MM-dd}")
            });

            column.Item().PaddingTop(6).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(2f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                    columns.RelativeColumn(1f);
                });

                table.Header(header =>
                {
                    header.Cell().Element(HeaderCell).Text(labels.Item);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsN);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsMean);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsStdDev);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsMin);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsMax);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsRange);
                    header.Cell().Element(HeaderCell).Text(labels.StatisticsCpk);
                });

                foreach (var row in statistics.Rows)
                {
                    table.Cell().Element(BodyCell).Text($"{row.Label} ({row.Unit})");
                    table.Cell().Element(BodyCell).Text(row.SampleCount.ToString(CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(row.Mean.ToString("0.###", CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(row.StandardDeviation.ToString("0.###", CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(row.Minimum.ToString("0.###", CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(row.Maximum.ToString("0.###", CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(row.Range.ToString("0.###", CultureInfo.InvariantCulture));
                    table.Cell().Element(BodyCell).Text(row.Cpk?.ToString("0.###", CultureInfo.InvariantCulture) ?? labels.Remaining);
                }
            });
        });
    }

    private static void ProductSection(
        IContainer container,
        ProfessionalReportData data,
        ProfessionalReportLabels labels)
    {
        if (data.Products.Count == 1)
        {
            var product = data.Products[0];
            var rows = new List<(string, string)>
            {
                (labels.SerialNumber, product.Sn),
                (labels.Model, product.ModelName),
                (labels.LineCode, product.LineNum.ToString(CultureInfo.InvariantCulture))
            };
            if (!string.IsNullOrWhiteSpace(product.MotorModel))
                rows.Add((labels.MotorModel, product.MotorModel));
            if (!string.IsNullOrWhiteSpace(product.ProductName))
                rows.Add((labels.ProductName, product.ProductName));
            if (!string.IsNullOrWhiteSpace(product.ProductModel))
                rows.Add((labels.ProductModel, product.ProductModel));
            rows.Add((labels.GeneratedAt, product.TestTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            rows.Add((labels.AcceptanceResult, product.Result));
            rows.Add((labels.Operator, OrDash(product.OperatorName, labels)));
            KeyValueTable(container, rows);
            return;
        }

        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(1.7f);
                columns.RelativeColumn(1.5f);
                columns.RelativeColumn(1f);
                columns.RelativeColumn(1.9f);
                columns.RelativeColumn(1f);
            });

            table.Header(header =>
            {
                header.Cell().Element(HeaderCell).Text("SN");
                header.Cell().Element(HeaderCell).Text(labels.Model);
                header.Cell().Element(HeaderCell).Text(labels.LineCode);
                header.Cell().Element(HeaderCell).Text(labels.GeneratedAt);
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceResult);
            });

            foreach (var product in data.Products)
            {
                table.Cell().Element(BodyCell).Text(product.Sn);
                table.Cell().Element(BodyCell).Text(product.ModelName);
                table.Cell().Element(BodyCell).Text(product.LineNum.ToString(CultureInfo.InvariantCulture));
                table.Cell().Element(BodyCell).Text(product.TestTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                table.Cell().Element(BodyCell).Text(product.Result);
            }
        });
    }

    private static void StepSection(
        IContainer container,
        IReadOnlyList<ReportStepResult> steps,
        ProfessionalReportLabels labels)
    {
        container.Column(column =>
        {
            foreach (var step in steps)
            {
                column.Item().PaddingTop(2).Text(step.StepName).FontSize(9.5f).Bold()
                    .FontColor(step.Status == ReportItemStatus.Fail ? Colors.Red.Darken2 : Colors.Green.Darken3);

                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.8f);
                        columns.RelativeColumn(1.2f);
                        columns.RelativeColumn(0.8f);
                        columns.RelativeColumn(1.2f);
                        columns.RelativeColumn(1.2f);
                        columns.RelativeColumn(1f);
                        columns.RelativeColumn(1.6f);
                    });

                    table.Header(header =>
                    {
                        header.Cell().Element(HeaderCell).Text(labels.Item);
                        header.Cell().Element(HeaderCell).Text(labels.Measured);
                        header.Cell().Element(HeaderCell).Text(string.Empty);
                        header.Cell().Element(HeaderCell).Text(labels.LowerLimit);
                        header.Cell().Element(HeaderCell).Text(labels.UpperLimit);
                        header.Cell().Element(HeaderCell).Text(labels.Judgement);
                        header.Cell().Element(HeaderCell).Text(labels.Reason);
                    });

                    foreach (var item in step.Items)
                    {
                        table.Cell().Element(BodyCell).Text(item.Label);
                        table.Cell().Element(BodyCell).Text(item.MeasuredValue);
                        table.Cell().Element(BodyCell).Text(item.Unit);
                        table.Cell().Element(BodyCell).Text(item.LowerLimit ?? labels.Remaining);
                        table.Cell().Element(BodyCell).Text(item.UpperLimit ?? labels.Remaining);
                        table.Cell().Element(BodyCell)
                            .Text(labels.StatusFor(item.Status))
                            .Bold()
                            .FontColor(StatusColor(item.Status));
                        table.Cell().Element(BodyCell).Text(labels.ReasonFor(item.ReasonCode));
                    }
                });

                column.Item().PaddingBottom(5);
            }
        });
    }

    private static void CurveSection(
        IContainer container,
        IReadOnlyList<ReportSamplePoint> samples,
        ProfessionalReportLabels labels)
    {
        var metrics = new (string Title, Func<ReportSamplePoint, double?> Selector, string Color)[]
        {
            (labels.CurveVoltage, x => x.VoltageV, "#1f77b4"),
            (labels.CurveCurrent, x => x.CurrentA, "#d62728"),
            (labels.CurvePower, x => x.PowerW, "#2ca02c"),
            (labels.CurvePressure, x => x.PressureKpa, "#9467bd")
        };

        container.Column(column =>
        {
            for (int i = 0; i < metrics.Length; i += 2)
            {
                column.Item().Row(row =>
                {
                    for (int j = i; j < Math.Min(i + 2, metrics.Length); j++)
                    {
                        var metric = metrics[j];
                        row.RelativeItem().PaddingRight(j == i ? 10 : 0).Column(cell =>
                        {
                            cell.Item().Text(metric.Title).FontSize(8).FontColor(Colors.Grey.Darken2);
                            string svg = BuildLineChart(samples.Select(metric.Selector), metric.Color);
                            if (svg.Length > 0)
                                cell.Item().Height(52).Svg(svg);
                            else
                                cell.Item().Text(labels.Remaining).FontSize(8);
                        });
                    }
                    if (i + 1 >= metrics.Length) row.RelativeItem();
                });
            }

            column.Item().PaddingTop(3).Text(
                    string.Join(" · ", samples.GroupBy(x => x.Step)
                        .Select(g => $"{g.Key} {g.Count()} pts")))
                .FontSize(7.5f).FontColor(Colors.Grey.Darken1);
        });
    }

    private static void AcceptanceSection(
        IContainer container,
        IReadOnlyList<ReportAcceptanceRow> rows,
        ProfessionalReportLabels labels)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(0.8f);
                columns.RelativeColumn(1.5f);
                columns.RelativeColumn(2.4f);
                columns.RelativeColumn(1.5f);
                columns.RelativeColumn(0.9f);
                columns.RelativeColumn(1.4f);
            });

            table.Header(header =>
            {
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceNo);
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceItem);
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceRequirement);
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceMeasured);
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceResult);
                header.Cell().Element(HeaderCell).Text(labels.AcceptanceRemark);
            });

            foreach (var row in rows)
            {
                table.Cell().Element(BodyCell).Text(row.No);
                table.Cell().Element(BodyCell).Text(row.Item);
                table.Cell().Element(BodyCell).Text(row.Requirement);
                table.Cell().Element(BodyCell).Text(row.Measured);
                table.Cell().Element(BodyCell).Text(labels.StatusFor(row.Status)).Bold().FontColor(StatusColor(row.Status));
                table.Cell().Element(BodyCell).Text(row.Remark);
            }
        });
    }

    private static void ConclusionSection(
        IContainer container,
        ProfessionalReportData data,
        ReportTexts texts,
        ProfessionalReportLabels labels)
    {
        container.Background(Colors.Grey.Lighten4).Padding(8).Column(column =>
        {
            column.Item().Text($"{texts.Result}: {data.OverallResult}").FontSize(10).Bold();
            if (data.Verdict != null)
            {
                column.Item().PaddingTop(2).Text(data.Verdict.Summary).FontSize(8.5f)
                    .FontColor(Colors.Grey.Darken2);
            }
            if (data.NgReasons.Count == 0)
            {
                column.Item().PaddingTop(2).Text(labels.NoNg).FontSize(8.5f);
                return;
            }

            column.Item().PaddingTop(4).Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(1.2f);
                    columns.RelativeColumn(1.5f);
                    columns.RelativeColumn(1.8f);
                    columns.RelativeColumn(3f);
                });

                table.Header(header =>
                {
                    header.Cell().Element(HeaderCell).Text(labels.Step);
                    header.Cell().Element(HeaderCell).Text(labels.Item);
                    header.Cell().Element(HeaderCell).Text(labels.Reason);
                    header.Cell().Element(HeaderCell).Text(labels.Measured);
                });

                foreach (var reason in data.NgReasons)
                {
                    table.Cell().Element(BodyCell).Text(reason.Step);
                    table.Cell().Element(BodyCell).Text(reason.Item);
                    table.Cell().Element(BodyCell).Text(labels.ReasonFor(reason.ReasonCode));
                    table.Cell().Element(BodyCell).Text(reason.Detail);
                }
            });
        });
    }

    private static void RemarksBox(IContainer container, string? remarks)
    {
        container.Border(0.5f).BorderColor(Colors.Grey.Lighten1)
            .MinHeight(44).Padding(6)
            .Text(string.IsNullOrWhiteSpace(remarks) ? " " : remarks)
            .FontSize(8.5f);
    }

    private static void SignatureSection(
        IContainer container,
        ProfessionalReportData data,
        ProfessionalReportLabels labels)
    {
        var signatures = new List<(string Label, string Name)>
        {
            (labels.Operator, data.OperatorName),
            (labels.Reviewer, data.ReviewerName)
        };
        if (data.TemplateKind is ReportTemplateKind.FAT or ReportTemplateKind.SAT)
        {
            signatures.Add((labels.SupplierSignature, string.Empty));
            signatures.Add((labels.CustomerSignature, string.Empty));
        }

        container.Row(row =>
        {
            foreach (var (label, name) in signatures)
            {
                row.RelativeItem().PaddingRight(10).Column(column =>
                {
                    column.Item().Height(30);
                    column.Item().BorderTop(0.7f).BorderColor(Colors.Grey.Darken1).PaddingTop(3)
                        .Text(label).FontSize(8).FontColor(Colors.Grey.Darken2);
                    column.Item().PaddingTop(2).Text(
                            string.IsNullOrWhiteSpace(name)
                                ? $"{labels.Date}: ____-__-__"
                                : $"{name}    {labels.Date}: {data.GeneratedAt:yyyy-MM-dd}")
                        .FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                });
            }
        });
    }

    private static void ComposeFooter(
        IContainer container,
        ProfessionalReportData data,
        ReportTexts texts,
        ProfessionalReportLabels labels)
    {
        container.BorderTop(0.6f).BorderColor(Colors.Grey.Lighten1).PaddingTop(4).Row(row =>
        {
            row.RelativeItem().Text(
                    $"{labels.GeneratedBy} {data.GeneratedBy}  ·  {labels.TemplateVersion} {data.TemplateVersion}")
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

    private static void KeyValueTable(IContainer container, IReadOnlyList<(string Label, string Value)> pairs)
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

            for (int i = 0; i < pairs.Count; i += 2)
            {
                table.Cell().Element(LabelCell).Text(pairs[i].Label);
                table.Cell().Element(ValueCell).Text(pairs[i].Value);
                if (i + 1 < pairs.Count)
                {
                    table.Cell().Element(LabelCell).Text(pairs[i + 1].Label);
                    table.Cell().Element(ValueCell).Text(pairs[i + 1].Value);
                }
                else
                {
                    table.Cell().Element(LabelCell).Text(string.Empty);
                    table.Cell().Element(ValueCell).Text(string.Empty);
                }
            }
        });
    }

    /// <summary>生成一条轻量 SVG 折线。点来自每步 3 个采样点，足以展示趋势与异常跳变。</summary>
    private static string BuildLineChart(IEnumerable<double?> values, string color)
    {
        var points = values.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        if (points.Count < 2) return string.Empty;

        double min = points.Min();
        double max = points.Max();
        if (Math.Abs(max - min) < 1e-9)
        {
            min -= 1;
            max += 1;
        }

        const double width = 520;
        const double height = 118;
        const double pad = 8;
        string polyline = string.Join(' ', points.Select((value, index) =>
        {
            double x = pad + index * (width - 2 * pad) / (points.Count - 1);
            double y = height - pad - (value - min) * (height - 2 * pad) / (max - min);
            return $"{x.ToString("0.##", CultureInfo.InvariantCulture)},{y.ToString("0.##", CultureInfo.InvariantCulture)}";
        }));

        string minText = min.ToString("0.##", CultureInfo.InvariantCulture);
        string maxText = max.ToString("0.##", CultureInfo.InvariantCulture);
        return "<svg xmlns='http://www.w3.org/2000/svg' width='520' height='118' viewBox='0 0 520 118'>" +
               "<rect width='520' height='118' fill='white'/>" +
               "<line x1='8' y1='8' x2='512' y2='8' stroke='#e5e7eb' stroke-width='1'/>" +
               "<line x1='8' y1='110' x2='512' y2='110' stroke='#e5e7eb' stroke-width='1'/>" +
               $"<polyline points='{polyline}' fill='none' stroke='{color}' stroke-width='2'/>" +
               $"<text x='10' y='16' font-size='8' fill='#6b7280'>{maxText}</text>" +
               $"<text x='10' y='108' font-size='8' fill='#6b7280'>{minText}</text>" +
               "</svg>";
    }

    private static string? ResolveLogoPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full = path.Trim();
        if (!Path.IsPathRooted(full))
            full = Path.Combine(AppContext.BaseDirectory, full);
        if (!File.Exists(full)) return null;
        return LogoExtensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase) ? full : null;
    }

    private static string OrDash(string? value, ProfessionalReportLabels labels)
        => string.IsNullOrWhiteSpace(value) ? labels.Remaining : value;

    private static string Format(double value, string format, string unit)
        => $"{value.ToString(format, CultureInfo.InvariantCulture)} {unit}";

    private static string Format(double? value, string format, string unit)
        => value.HasValue ? Format(value.Value, format, unit) : "—";


    private static Color StatusColor(ReportItemStatus status) => status switch
    {
        ReportItemStatus.Pass => Colors.Green.Darken3,
        ReportItemStatus.Fail => Colors.Red.Darken2,
        ReportItemStatus.Uncertain => Colors.Orange.Darken2,
        ReportItemStatus.Invalid or ReportItemStatus.Error => Colors.Purple.Darken2,
        _ => Colors.Grey.Darken1
    };

    private static IContainer LabelCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(3).PaddingRight(4)
            .DefaultTextStyle(x => x.FontColor(Colors.Grey.Darken2).FontSize(8));

    private static IContainer ValueCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(3).PaddingRight(4)
            .DefaultTextStyle(x => x.FontSize(8));

    private static IContainer HeaderCell(IContainer container)
        => container.Background(Colors.Grey.Lighten3)
            .BorderBottom(0.6f).BorderColor(Colors.Grey.Darken1)
            .PaddingVertical(4).PaddingHorizontal(3)
            .DefaultTextStyle(x => x.Bold().FontSize(8));

    private static IContainer BodyCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(4).PaddingHorizontal(3)
            .DefaultTextStyle(x => x.FontSize(8));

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
                    // TTC 注册失败时仍可按家族名使用系统字体。
                }

                _fontFamily = family;
                return;
            }
        }
    }
}