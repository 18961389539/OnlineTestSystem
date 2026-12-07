using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnlineTestSystem.Core.Models;
using ZXing;
using ZXing.Common;
using ZXing.Rendering;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>标签尺寸与目标打印机。尺寸单位 mm，与热敏标签的标称尺寸一致。</summary>
public sealed record LabelOptions(string PrinterName, double WidthMm, double HeightMm)
{
    /// <summary>
    /// 历史兼容重载：尺寸取自全局设置。
    /// 新代码应使用配方尺寸（<see cref="From(string, double, double)"/>），
    /// 因为标签规格已随配方走，不同机型可以不同。
    /// </summary>
    public static LabelOptions From(AppRuntimeSettings settings)
    {
#pragma warning disable CS0618 // 合法用途：补打历史标签时若机型已删除，回退到全局旧值
        return new LabelOptions(
            settings.LabelPrinterName ?? string.Empty,
            settings.LabelWidthMm > 0 ? settings.LabelWidthMm : 60,
            settings.LabelHeightMm > 0 ? settings.LabelHeightMm : 40);
#pragma warning restore CS0618
    }

    /// <summary>打印机名来自工位设置（全局唯一物理打印机），尺寸来自配方。</summary>
    public static LabelOptions From(string? printerName, double widthMm, double heightMm) => new(
        printerName ?? string.Empty,
        widthMm > 0 ? widthMm : 60,
        heightMm > 0 ? heightMm : 40);
}

/// <summary>
/// 生成固定尺寸的标签文档（型号 / 结果 / Code128 条码 / SN / 日期 / 线体）。
/// 用 FixedDocument 而不是位图：热敏打印机按矢量绘制，条码边缘不会因缩放发虚。
/// </summary>
public sealed class LabelDocumentBuilder
{
    private const double DipPerMm = 96.0 / 25.4;

    public FixedDocument Build(TestRecord record, LabelOptions options)
    {
        double width = Math.Max(20, options.WidthMm) * DipPerMm;
        double height = Math.Max(15, options.HeightMm) * DipPerMm;
        double pad = Math.Max(2.0, height * 0.038);

        var page = new FixedPage
        {
            Width = width,
            Height = height,
            Background = Brushes.White
        };

        var canvas = new Canvas { Width = width, Height = height };
        FixedPage.SetLeft(canvas, 0);
        FixedPage.SetTop(canvas, 0);
        page.Children.Add(canvas);

        // 第一行：型号（左） + 结果（右）
        var model = new TextBlock
        {
            Text = record.ModelName,
            FontSize = Font(height, 0.085, 7.5),
            FontWeight = FontWeights.SemiBold,
            Width = width * 0.6,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brushes.Black
        };
        Canvas.SetLeft(model, pad);
        Canvas.SetTop(model, pad * 0.7);
        canvas.Children.Add(model);

        var result = new TextBlock
        {
            Text = record.TestValue,
            FontSize = Font(height, 0.14, 9),
            FontWeight = FontWeights.Bold,
            Width = width * 0.32,
            TextAlignment = TextAlignment.Right,
            Foreground = Brushes.Black
        };
        Canvas.SetLeft(result, width - pad - width * 0.32);
        Canvas.SetTop(result, pad * 0.45);
        canvas.Children.Add(result);

        // 条码：占用中段最大高度；SN 为空或编码失败时退化为纯文本
        double barcodeTop = height * 0.27;
        double barcodeHeight = height * 0.32;
        double barcodeWidth = width - pad * 2;

        if (!string.IsNullOrWhiteSpace(record.Sn) && TryCreateBarcode(record.Sn, barcodeWidth, barcodeHeight, out var barcode))
        {
            var image = new Image
            {
                Source = barcode,
                Width = barcodeWidth,
                Height = barcodeHeight,
                Stretch = Stretch.Uniform
            };
            Canvas.SetLeft(image, pad);
            Canvas.SetTop(image, barcodeTop);
            canvas.Children.Add(image);
        }

        var sn = new TextBlock
        {
            Text = record.Sn,
            FontSize = Font(height, 0.08, 7),
            FontWeight = FontWeights.Medium,
            Width = width - pad * 2,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brushes.Black
        };
        Canvas.SetLeft(sn, pad);
        Canvas.SetTop(sn, height * 0.655);
        canvas.Children.Add(sn);

        // 末行：日期（左） + 线体（右）
        var time = new TextBlock
        {
            Text = record.AddTime.ToString("yyyy-MM-dd HH:mm"),
            FontSize = Font(height, 0.062, 6),
            Width = width * 0.68,
            Foreground = Brushes.Black
        };
        Canvas.SetLeft(time, pad);
        Canvas.SetTop(time, height - pad - height * 0.075);
        canvas.Children.Add(time);

        var line = new TextBlock
        {
            Text = $"L{record.LineNum}",
            FontSize = Font(height, 0.062, 6),
            Width = width * 0.22,
            TextAlignment = TextAlignment.Right,
            Foreground = Brushes.Black
        };
        Canvas.SetLeft(line, width - pad - width * 0.22);
        Canvas.SetTop(line, height - pad - height * 0.075);
        canvas.Children.Add(line);

        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = new Size(width, height);
        var content = new PageContent();
        ((IAddChild)content).AddChild(page);
        document.Pages.Add(content);
        return document;
    }

    private static double Font(double height, double ratio, double min)
        => Math.Max(min, height * ratio);

    private static bool TryCreateBarcode(string content, double width, double height, out BitmapSource? bitmap)
    {
        bitmap = null;
        try
        {
            // 3 像素/DIP ≈ 288dpi，足够 203dpi 热敏机清晰打印
            int pixelWidth = Math.Max(120, (int)(width * 3));
            int pixelHeight = Math.Max(40, (int)(height * 3));

            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.CODE_128,
                Options = new EncodingOptions
                {
                    Width = pixelWidth,
                    Height = pixelHeight,
                    Margin = 0,
                    PureBarcode = true
                }
            };

            PixelData data = writer.Write(content);
            var source = BitmapSource.Create(
                data.Width, data.Height, 96, 96,
                PixelFormats.Bgra32, null, data.Pixels, data.Width * 4);
            source.Freeze();
            bitmap = source;
            return true;
        }
        catch
        {
            // 条码内容超出 Code128 能力或编码库异常时，标签仍要能打印（只剩文字）
            return false;
        }
    }
}
