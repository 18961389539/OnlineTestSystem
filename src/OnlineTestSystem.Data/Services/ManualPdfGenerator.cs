using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OnlineTestSystem.Data.Services;

public sealed record ManualPdfSection(string Title, string Body);

public sealed record ManualPdfData(string Title, string Subtitle, IReadOnlyList<ManualPdfSection> Sections);

public sealed class ManualPdfGenerator
{
    private static readonly object FontLock = new();
    private static bool _fontInitialized;
    private static string _fontFamily = "Microsoft YaHei";

    public string Generate(ManualPdfData data, string outputPath)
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

                page.Header().Element(x => ComposeHeader(x, data));
                page.Content().Element(x => ComposeContent(x, data));
                page.Footer().AlignCenter().Text(text =>
                {
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);

        return outputPath;
    }

    private static void ComposeHeader(IContainer container, ManualPdfData data)
    {
        container.PaddingBottom(10).BorderBottom(1.2f).BorderColor(Colors.Grey.Darken2)
            .Column(column =>
            {
                column.Item().Text(data.Title).FontSize(17).Bold();
                column.Item().PaddingTop(3).Text(data.Subtitle).FontSize(9).FontColor(Colors.Grey.Darken1);
            });
    }

    private static void ComposeContent(IContainer container, ManualPdfData data)
    {
        container.PaddingTop(8).Column(column =>
        {
            column.Spacing(8);
            foreach (var section in data.Sections)
            {
                column.Item().PaddingTop(6).Text(section.Title).FontSize(13).Bold();
                column.Item().Text(section.Body).FontSize(9);
            }
        });
    }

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
                    // ignored
                }

                _fontFamily = family;
                return;
            }
        }
    }
}