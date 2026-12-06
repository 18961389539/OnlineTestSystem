using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class ConfigPackageWindowTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Window_LoadsWithPreview_AndDefaultsToAllScopes()
        => ui.RunAsync(() =>
        {
            var preview = new ConfigPackagePreview(
                SourceMachine: "PC-01",
                CreatedAt: new DateTime(2026, 12, 5, 0, 20, 0),
                AppVersion: "1.0.0",
                Note: "line clone",
                NewModels: new[] { "C3003-B4" },
                UpdatedModels: new[] { "C3003-B3" },
                CalibrationCount: 2,
                Warnings: new[] { "CfgWarnVersionDiff" });

            var window = new ConfigPackageWindow(preview);
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Equal(ConfigImportScope.All, window.SelectedScope);

                string? output = Environment.GetEnvironmentVariable("OTS_CONFIG_UI_OUT");
                if (!string.IsNullOrWhiteSpace(output) && window.Content is FrameworkElement root)
                {
                    var bitmap = new RenderTargetBitmap(
                        (int)Math.Ceiling(root.ActualWidth),
                        (int)Math.Ceiling(root.ActualHeight),
                        96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(output);
                    encoder.Save(stream);
                }
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });
}
