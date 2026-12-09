using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class SplashWindowTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task SplashWindow_UpdatesVersionStatusPercentAndCompletionColor()
        => ui.RunAsync(() =>
        {
            var splash = new SplashWindow { ShowActivated = false };
            try
            {
                splash.Show();
                splash.UpdateLayout();

                var txtVersion = Assert.IsType<TextBlock>(splash.FindName("TxtVersion"));
                var txtStatus = Assert.IsType<TextBlock>(splash.FindName("TxtStatus"));
                var txtPercent = Assert.IsType<TextBlock>(splash.FindName("TxtPercent"));
                var bar = Assert.IsType<ProgressBar>(splash.FindName("BarProgress"));

                Assert.Contains(ReportTextsProvider.SoftwareVersion, txtVersion.Text);
                Assert.DoesNotContain("2026.08", txtVersion.Text);
                Assert.DoesNotContain("EF Core", txtVersion.Text);

                splash.SetStatus("Connecting hardware...", 0.65);
                splash.UpdateLayout();
                Assert.Equal("Connecting hardware...", txtStatus.Text);
                Assert.Equal("65%", txtPercent.Text);

                splash.SetStatus("Ready", 1.5);
                splash.UpdateLayout();
                Assert.Equal("Ready", txtStatus.Text);
                Assert.Equal("100%", txtPercent.Text);
                Assert.Same(Application.Current.TryFindResource("Brush.Pass"), bar.Foreground);
            }
            finally
            {
                splash.Close();
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task SplashWindow_RendersCleanly_AcrossThemesMaxScaleAndLongGermanText()
        => ui.RunAsync(() =>
        {
            bool originalTheme = App.IsDarkTheme;
            double originalScale = App.UiScale;

            try
            {
                foreach (bool dark in new[] { false, true })
                {
                    App.ApplyTheme(dark, persist: false);
                    App.ApplyUiScale(1.5, persist: false);
                    App.ApplyLanguage("de-DE", persist: false);

                    var splash = new SplashWindow { ShowActivated = false };
                    try
                    {
                        splash.Show();
                        splash.SetStatus("Nicht gespeicherte Testergebnisse werden erneut gespeichert...", 0.45);
                        splash.UpdateLayout();

                        Assert.True(splash.AllowsTransparency);
                        Assert.Equal(Brushes.Transparent, splash.Background);
                        Assert.True(splash.ActualWidth >= 550);
                        Assert.True(splash.ActualHeight >= 320);
                    }
                    finally
                    {
                        splash.Close();
                    }
                }
            }
            finally
            {
                App.ApplyTheme(originalTheme, persist: false);
                App.ApplyUiScale(originalScale, persist: false);
                App.ApplyLanguage("zh-CN", persist: false);
            }

            return Task.CompletedTask;
        });
}
