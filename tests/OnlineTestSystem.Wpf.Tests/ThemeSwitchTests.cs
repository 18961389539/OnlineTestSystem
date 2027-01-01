using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Converters;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 主题即时切换：换肤不重启进程，资源字典替换后：
/// 转换器返回的主题画刷、代码缓存的主题画刷（VM / 自绘控件）都要跟上新主题，
/// 否则深色底上会残留浅色字或浅色描边。
/// </summary>
[Collection(WpfCollection.Name)]
public class ThemeSwitchTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task ApplyTheme_RefreshesConverterBrushesAndCachedControlBrushes()
        => ui.RunAsync(async () =>
        {
            bool originalDark = App.IsDarkTheme;
            App.ApplyTheme(false, persist: false);
            var state = new ProbeState { State = DebugChannelState.Off };
            var stateText = new TextBlock { DataContext = state };
            stateText.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(ProbeState.State))
            {
                Converter = new ChannelStateBrushConverter()
            });
            var row = new MeasurementRow
            {
                Label = "Flow",
                Unit = "L/s",
                Lower = "0",
                Upper = "100",
                Value = MeasuredField.FromValue(50, JudgementStatus.Ok)
            };
            var trend = new HistoryTrendChart { OkCount = 95, NgCount = 5 };
            var host = new Window
            {
                Content = new StackPanel { Children = { stateText, row, trend } },
                Width = 900,
                Height = 500,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000
            };
            host.Show();
            try
            {
                await Application.Current!.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                var marker = Assert.IsType<Ellipse>(row.FindName("MarkerDot"));
                var rateText = Assert.IsType<TextBlock>(trend.FindName("TxtRate"));
                Color lightText = ColorOf(stateText.Foreground);
                Color lightMarker = ColorOf(marker.Fill);
                Color lightRate = ColorOf(rateText.Foreground);

                App.ApplyTheme(true, persist: false);
                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                // 转换器绑定：换肤后必须重新求值到深色主题的语义色。
                Assert.True(App.IsDarkTheme);
                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.PassText")), ColorOf(stateText.Foreground));
                Assert.NotEqual(lightText, ColorOf(stateText.Foreground));

                // 自绘/代码取色控件：标尺圆点与良率文字不得停留在旧主题画刷。
                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.Pass")), ColorOf(marker.Fill));
                Assert.NotEqual(lightMarker, ColorOf(marker.Fill));
                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.PassText")), ColorOf(rateText.Foreground));
                Assert.NotEqual(lightRate, ColorOf(rateText.Foreground));
            }
            finally
            {
                host.Close();
                App.ApplyTheme(originalDark, persist: false);
            }
        });

    [Fact]
    public Task SystemSettingsViewModel_RefreshesCachedStatusBrushesOnThemeChange()
        => ui.RunAsync(async () =>
        {
            bool originalDark = App.IsDarkTheme;
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_theme_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var options = new DbContextOptionsBuilder<AppDbContext>()
                    .UseSqlite($"Data Source={Path.Combine(tempDir, "theme.db")}")
                    .Options;
                var factory = new ProbeDbFactory(options);
                await using (var db = await factory.CreateDbContextAsync())
                    await DatabaseInitializer.InitializeAsync(db);

                App.ApplyTheme(false, persist: false);
                var vm = new SystemSettingsViewModel(new OnlineTestRepository(factory));
                await vm.LoadAsync();
                vm.UseMockHardware = true;
                vm.ShowValidationNotice("probe error");
                Color lightValidation = ColorOf(vm.PortValidationBrush);
                Color lightNotice = ColorOf(vm.StatusNoticeBrush);

                App.ApplyTheme(true, persist: false);
                vm.OnThemeChanged();

                var pass = ColorOf(Application.Current!.TryFindResource("Brush.PassText"));
                var fail = ColorOf(Application.Current.TryFindResource("Brush.FailText"));
                Assert.Equal(pass, ColorOf(vm.PortValidationBrush));
                Assert.Equal(pass, ColorOf(vm.ConnectionSummaryBrush));
                Assert.Equal(fail, ColorOf(vm.StatusNoticeBrush));
                Assert.NotEqual(lightValidation, ColorOf(vm.PortValidationBrush));
                Assert.NotEqual(lightNotice, ColorOf(vm.StatusNoticeBrush));
            }
            finally
            {
                App.ApplyTheme(originalDark, persist: false);
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task ToggleThemeCommand_AppliesImmediately_WithoutRestart()
        => ui.RunAsync(async () =>
        {
            bool originalDark = App.IsDarkTheme;
            App.ApplyTheme(false, persist: false);
            var factory = new ProbeDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
            var repo = new OnlineTestRepository(factory);
            var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(repo, hw, engine);
            using var services = new ServiceCollection().BuildServiceProvider();
            var window = new MainWindow(vm, services);
            try
            {
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(1200, 800));
                content.Arrange(new Rect(0, 0, 1200, 800));
                content.UpdateLayout();
                Color lightBackground = ColorOf(window.Background);

                vm.ToggleThemeCommand.Execute(null);
                content.UpdateLayout();

                // 即时生效：主题资源已换、窗口背景已变，进程与窗口保持原实例（不重启）。
                Assert.True(vm.IsDarkTheme);
                Assert.True(App.IsDarkTheme);
                Assert.Contains("Theme.Dark.xaml", FindThemeDictionary()!.Source!.OriginalString, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(ColorOf(Application.Current!.TryFindResource("Brush.WindowBackground")), ColorOf(window.Background));
                Assert.NotEqual(lightBackground, ColorOf(window.Background));
                Assert.False(window.Dispatcher.HasShutdownStarted);

                vm.ToggleThemeCommand.Execute(null);
                content.UpdateLayout();
                Assert.False(vm.IsDarkTheme);
                Assert.False(App.IsDarkTheme);
                Assert.Contains("Theme.xaml", FindThemeDictionary()!.Source!.OriginalString, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                window.Close();
                App.ApplyTheme(originalDark, persist: false);
            }
        });

    /// <summary>
    /// HandyControl 控件模板引用的画刷（RegionBrush / PrimaryTextBrush / BorderBrush…）必须随深/浅主题即时切换：
    /// 它们由 Theme.xaml / Theme.Dark.xaml 的桥接画刷提供，运行时换肤后要解析到新主题的语义色，
    /// 否则按钮、下拉框、复选框会停在旧主题配色（深底黑字 / 浅底白字）。
    /// </summary>
    [Fact]
    public Task ApplyTheme_SwitchesHandyControlBridgeBrushes_AtRuntime()
        => ui.RunAsync(async () =>
        {
            bool originalDark = App.IsDarkTheme;
            try
            {
                App.ApplyTheme(false, persist: false);
                Color lightRegion = ColorOf(Application.Current!.TryFindResource("RegionBrush"));
                Color lightText = ColorOf(Application.Current.TryFindResource("PrimaryTextBrush"));
                Color lightBorder = ColorOf(Application.Current.TryFindResource("BorderBrush"));
                Color lightPrimary = ColorOf(Application.Current.TryFindResource("PrimaryBrush"));

                App.ApplyTheme(true, persist: false);
                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.Surface")), ColorOf(Application.Current.TryFindResource("RegionBrush")));
                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.TextPrimary")), ColorOf(Application.Current.TryFindResource("PrimaryTextBrush")));
                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.Outline")), ColorOf(Application.Current.TryFindResource("BorderBrush")));
                Assert.Equal(ColorOf(Application.Current.TryFindResource("Brush.PrimaryButton")), ColorOf(Application.Current.TryFindResource("PrimaryBrush")));
                Assert.NotEqual(lightRegion, ColorOf(Application.Current.TryFindResource("RegionBrush")));
                Assert.NotEqual(lightText, ColorOf(Application.Current.TryFindResource("PrimaryTextBrush")));
                Assert.NotEqual(lightBorder, ColorOf(Application.Current.TryFindResource("BorderBrush")));
                Assert.NotEqual(lightPrimary, ColorOf(Application.Current.TryFindResource("PrimaryBrush")));
            }
            finally
            {
                App.ApplyTheme(originalDark, persist: false);
            }
        });

    private static ResourceDictionary? FindThemeDictionary()
        => Application.Current!.Resources.MergedDictionaries.FirstOrDefault(d =>
            (d.Source?.OriginalString ?? string.Empty).Contains("Theme.", StringComparison.OrdinalIgnoreCase)
            && !(d.Source?.OriginalString ?? string.Empty).Contains("HandyControl", StringComparison.OrdinalIgnoreCase));

    private static Color ColorOf(object? brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private sealed class ProbeState
    {
        public DebugChannelState State { get; set; }
    }

    private sealed class ProbeDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
