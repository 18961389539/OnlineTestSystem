using System.IO;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class LabelDocumentTests(WpfDispatcherFixture ui)
{
    private const double DipPerMm = 96.0 / 25.4;

    private static TestRecord Record(string sn = "SN-0001") => new()
    {
        RecId = "20261204230000",
        Sn = sn,
        ModelName = "C3003-B3",
        LineNum = 2,
        AddTime = new DateTime(2026, 12, 4, 23, 0, 0),
        TestValue = "OK"
    };

    [Fact]
    public Task Build_UsesConfiguredMillimetreSize()
        => ui.RunAsync(() =>
        {
            var document = new LabelDocumentBuilder().Build(Record(), new LabelOptions(string.Empty, 60, 40));

            Assert.Single(document.Pages);
            var page = Assert.IsType<FixedPage>(document.Pages[0].Child);
            Assert.Equal(60 * DipPerMm, page.Width, 1);
            Assert.Equal(40 * DipPerMm, page.Height, 1);
            return Task.CompletedTask;
        });

    [Fact]
    public Task Build_DrawsBarcodeAndKeyFields()
        => ui.RunAsync(() =>
        {
            var document = new LabelDocumentBuilder().Build(Record(), new LabelOptions(string.Empty, 60, 40));
            var canvas = CanvasOf(document);

            var image = Assert.Single(canvas.Children.OfType<Image>());
            var bitmap = Assert.IsAssignableFrom<BitmapSource>(image.Source);
            Assert.True(bitmap.PixelWidth > 100, $"barcode too narrow: {bitmap.PixelWidth}px");
            Assert.True(bitmap.PixelHeight > 40, $"barcode too short: {bitmap.PixelHeight}px");

            var texts = canvas.Children.OfType<TextBlock>().Select(x => x.Text).ToList();
            Assert.Contains("SN-0001", texts);
            Assert.Contains("C3003-B3", texts);
            Assert.Contains("OK", texts);
            Assert.Contains(texts, x => x.StartsWith("2026-12-04", StringComparison.Ordinal));
            Assert.Contains("L2", texts);
            return Task.CompletedTask;
        });

    [Fact]
    public Task Build_WithoutSn_StillProducesPrintablePage()
        => ui.RunAsync(() =>
        {
            var document = new LabelDocumentBuilder().Build(Record(string.Empty), new LabelOptions(string.Empty, 60, 40));
            var canvas = CanvasOf(document);

            Assert.Empty(canvas.Children.OfType<Image>());
            Assert.NotEmpty(canvas.Children.OfType<TextBlock>());
            return Task.CompletedTask;
        });

    [Fact]
    public Task Build_RendersNonBlankBitmap()
        => ui.RunAsync(() =>
        {
            var document = new LabelDocumentBuilder().Build(Record(), new LabelOptions(string.Empty, 60, 40));
            var page = Assert.IsType<FixedPage>(document.Pages[0].Child);

            double scale = 3;
            int pixelWidth = (int)Math.Ceiling(page.Width * scale);
            int pixelHeight = (int)Math.Ceiling(page.Height * scale);

            page.Measure(new System.Windows.Size(page.Width, page.Height));
            page.Arrange(new System.Windows.Rect(0, 0, page.Width, page.Height));
            page.UpdateLayout();

            var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(page);

            int stride = pixelWidth * 4;
            var pixels = new byte[stride * pixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);

            int darkPixels = 0;
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                if (pixels[i + 3] > 0 && pixels[i] < 120 && pixels[i + 1] < 120 && pixels[i + 2] < 120)
                    darkPixels++;
            }
            Assert.True(darkPixels > 500, $"label looks blank: only {darkPixels} dark pixels");

            string? output = Environment.GetEnvironmentVariable("OTS_LABEL_OUT");
            if (!string.IsNullOrWhiteSpace(output))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(output);
                encoder.Save(stream);
            }

            return Task.CompletedTask;
        });

    [Fact]
    public void LabelOptions_FallsBackToDefaultSize_WhenSettingsAreZero()
    {
        // 这里刻意测「全局旧字段」那条历史重载：机型被删除后补打标签只能退到全局值
#pragma warning disable CS0618
        var options = LabelOptions.From(new AppRuntimeSettings
        {
            LabelPrinterName = "  Zebra  ",
            LabelWidthMm = 0,
            LabelHeightMm = 0
        });
#pragma warning restore CS0618

        Assert.Equal(60, options.WidthMm);
        Assert.Equal(40, options.HeightMm);
        Assert.Equal("  Zebra  ", options.PrinterName);
    }

    private static Canvas CanvasOf(FixedDocument document)
    {
        var page = Assert.IsType<FixedPage>(document.Pages[0].Child);
        return Assert.IsType<Canvas>(page.Children[0]);
    }
}
