using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// UI 走查用的截图工具，**默认不跑**：设环境变量 <c>OTS_UI_SNAPSHOT=1</c> 才会渲染。
/// <para>
/// 为什么用离屏渲染而不是真的开窗口点一遍：截图可以在 CI/无人值守下重复得到同一张图，
/// 而且用的是真实 ViewModel + 真实数据库（含演示数据），布局、绑定、文案缺失一样能看出来。
/// 它不能替代人工点击（交互、动画、焦点顺序看不到），但足以发现"挤变形 / 空白 / 文本被裁"这类问题。
/// </para>
/// <para>
/// 输出到 <c>%TEMP%\ots-ui-snapshot\</c>，文件名即场景名。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class UiSnapshotTests(WpfDispatcherFixture ui)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("OTS_UI_SNAPSHOT") == "1";

    private const double Width = 1360;
    private const double Height = 820;

    [Fact]
    public Task CaptureKeyScreens() => Enabled
        ? ui.RunAsync(CaptureWithScaleAsync)
        : Task.CompletedTask;

    /// <summary>
    /// 可选 <c>OTS_UI_SCALE</c>（如 1.1）按指定界面缩放渲染，<c>OTS_UI_THEME</c>（dark）按深色主题渲染，
    /// <c>OTS_UI_SNAPSHOT_DIR</c> 指定输出目录；
    /// 用来走查 110% 字号下固定宽度/高度的控件会不会把文案裁掉，以及深/浅主题的配色对比度。
    /// </summary>
    private static async Task CaptureWithScaleAsync()
    {
        double scale = 1.0;
        string? scaleText = Environment.GetEnvironmentVariable("OTS_UI_SCALE");
        if (!string.IsNullOrWhiteSpace(scaleText)
            && double.TryParse(scaleText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed)
            && parsed > 0)
        {
            scale = parsed;
        }

        bool dark = string.Equals(Environment.GetEnvironmentVariable("OTS_UI_THEME"), "dark",
            StringComparison.OrdinalIgnoreCase);

        string outDir = Environment.GetEnvironmentVariable("OTS_UI_SNAPSHOT_DIR") is { Length: > 0 } customDir
            ? customDir
            : Path.Combine(Path.GetTempPath(), "ots-ui-snapshot");

        double originalScale = App.UiScale;
        bool originalDark = App.IsDarkTheme;
        // 走查与真实 App.xaml 保持同一资源顺序：HandyControl 皮肤 + 控件模板先合并，应用主题与文案随后覆盖。
        // 否则截图里的 Button/ComboBox/DatePicker 会退回经典 Aero 外观，看不出深色主题下真实控件的配色。
        var dictionaries = Application.Current!.Resources.MergedDictionaries;
        var hcSkin = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml", UriKind.Absolute)
        };
        var hcTheme = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/HandyControl;component/Themes/Theme.xaml", UriKind.Absolute)
        };
        dictionaries.Insert(0, hcSkin);
        dictionaries.Insert(1, hcTheme);
        App.ApplyUiScale(scale, persist: false);
        App.ApplyTheme(dark, persist: false);
        try
        {
            await CaptureAsync(outDir);
        }
        finally
        {
            App.ApplyUiScale(originalScale, persist: false);
            App.ApplyTheme(originalDark, persist: false);
            dictionaries.Remove(hcSkin);
            dictionaries.Remove(hcTheme);
        }
    }

    private static async Task CaptureAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);

        string dbDir = Path.Combine(Path.GetTempPath(), $"ots_ui_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dbDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(dbDir, "ui.db")}")
            .Options;
        var factory = new UiDbFactory(options);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await DatabaseInitializer.InitializeAsync(db);
        }

        // 演示数据：DEMO- 前缀，不参与产量统计，用固定种子保证截图可复现
        var demo = new DemoDataService(factory);
        await demo.GenerateAsync(new DemoDataOptions(Days: 14, RecordsPerDay: 60, Seed: 20261211));

        // ── 1. 主测试台（就绪灯） ───────────────────────────────
        await using (var hw = new HardwareManager())
        {
            var mainVm = new MainViewModel(
                new OnlineTestRepository(factory), hw,
                new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource));
            await mainVm.ReloadConfigurationAsync();

            using var services = new ServiceCollection().BuildServiceProvider();
            var window = new MainWindow(mainVm, services);
            var content = (FrameworkElement)window.Content;
            Render(content, Path.Combine(outDir, "01-testbench.png"));

            // 就绪灯展开态：单独再渲染一张，走查 5 行的排版
            mainVm.Readiness.IsExpanded = true;
            content.UpdateLayout();
            Render(content, Path.Combine(outDir, "02-testbench-readiness-expanded.png"));

            // 工位头 + 就绪灯放大：确认两行没有叠在一起、机型行没有被挤变形
            if (window.FindName("BenchHeader") is FrameworkElement header)
                RenderZoom(header, Path.Combine(outDir, "09-bench-header-zoom.png"), scale: 2.4);

            // NG 停机待确认：动作卡两个按钮 + 判定条 + 六项测量的首屏排版
            mainVm.Readiness.IsExpanded = false;
            mainVm.OnSnapshotUpdated(new TestSnapshot
            {
                Phase = TestPhase.WaitingNgConfirm,
                OverallStatus = JudgementStatus.Ng,
                StepIndex = 1,
                TotalSteps = 2,
                StepProgress = 1,
                CanContinueAfterNgHold = true,
                StepJudgements =
                [
                    new(TestSteps.Open, JudgeItemKeys.Flow, 1, 10, 20, JudgementStatus.Ng)
                ],
                StepMessage = Loc.T("StepNgHold", "NG detected - test stopped, waiting for manual confirmation"),
                LiveRevision = 1
            });
            await Application.Current!.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            content.UpdateLayout();
            Render(content, Path.Combine(outDir, "10-testbench-ng-hold.png"));

            // 侧边栏收起：导航列缩到 0 宽，工作区拿回全部横向空间，标题栏切换按钮保留
            if (window.FindName("SidebarToggleButton") is Button sidebarToggle)
            {
                sidebarToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                content.UpdateLayout();
                Render(content, Path.Combine(outDir, "15-testbench-sidebar-collapsed.png"));
            }

            // 换型按钮与页面说明按钮：小尺寸按钮最容易出现"文案被裁成空框"
            window.Close();
        }

        // ── 2. 机种配方页：默认折叠 / 自定义口径自动展开 ───────────
        {
            var vm = new ModelSettingsViewModel(new OnlineTestRepository(factory));
            await vm.LoadAsync();
            var page = new ModelSettingsPageView { DataContext = vm };
            Render(page, Path.Combine(outDir, "03-models-default.png"), measureHeight: 1600);

            vm.LegacyDivideMaxHBy3 = false;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "04-models-customized.png"), measureHeight: 1600);

            // 折叠区放大：箭头图标与徽标在这个尺寸下才能判断清不清楚
            if (page.FindName("CaliberSection") is FrameworkElement section)
                RenderZoom(section, Path.Combine(outDir, "08-caliber-section-zoom.png"));
        }

        // ── 3. 质量页：一句话结论卡（真实统计） ─────────────────────
        {
            var repo = new OnlineTestRepository(factory);
            var statsService = new QualityStatisticsService(factory);
            using var vm = new QualityStatsViewModel(repo, statsService);

            var query = new QualityQuery(DateTime.Today.AddDays(-13), DateTime.Today);
            var summary = await statsService.BuildAsync(query);
            vm.ApplySummary(summary);

            var page = new QualityStatsPageView { DataContext = vm };
            Render(page, Path.Combine(outDir, "05-quality-conclusion.png"), measureHeight: 1200);
        }

        // ── 4. 校准页：试算预览 ───────────────────────────────────
        {
            var vm = new CalibrationViewModel(new OnlineTestRepository(factory));
            await vm.LoadAsync(220, 220);
            vm.SetRawSample(new CalibrationRawSample(
                Flow_Ls: 12.345, Flow_M3Min: 0.7407, Power: 456.7891, Current: 2.3456,
                RawP2: 98.7654, RawEta: 21.6042, CorrectH: 12.3456, FlowUnit: FlowUnit.LiterPerSecond));

            var page = new CalibrationPageView();
            page.BindCalibrationForTests(vm);
            Render(page, Path.Combine(outDir, "06-calibration-preview-before.png"), measureHeight: 1200);

            vm.KOpenQ = 1.06;
            vm.KOpenPow = 0.94;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "07-calibration-preview-changed.png"), measureHeight: 1200);
        }

        // ── 4b. 设备调试页：开关量 + 仪表 + 可编程电源面板 ───────────
        {
            var repo = new OnlineTestRepository(factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            settings.EnablePowerSupply = true;
            settings.EnableAcPowerSource = true;
            await repo.SaveRuntimeSettingsAsync(settings);

            await using var hw = new HardwareManager();
            var vm = new DeviceDebugViewModel(hw, repo);
            await vm.InitializeAsync();
            var page = new DeviceDebugPageView();
            page.BindViewModel(vm);
            Render(page, Path.Combine(outDir, "14-device-debug.png"), measureHeight: 2300);
            await vm.CleanupAsync();
        }

        // ── 5. 历史记录页（演示数据已在库） ─────────────────────────
        {
            var vm = new HistoryQueryViewModel(
                new OnlineTestRepository(factory), new ExcelReportExporter());
            // 演示数据条码以 DEMO- 开头：用关键字命中即可，避免纠结日期范围开关
            vm.Keyword = "DEMO";
            await vm.QueryCommand.ExecuteAsync(null);

            var page = new HistoryPageView { DataContext = vm };
            Render(page, Path.Combine(outDir, "11-history-list.png"), measureHeight: 900);

            // 页头良率数字很小：用同一组数值单独放大，确认小数点和百分号没有被裁掉
            var rateZoom = new HistoryTrendChart
            {
                Width = 400,
                OkCount = vm.QueryOkCount,
                NgCount = vm.QueryNgCount
            };
            RenderZoom(rateZoom, Path.Combine(outDir, "11-history-rate-zoom.png"), scale: 4);
        }

        // ── 6. 系统设置页：6 个分类全渲染 + 1024×600 窄屏走查（深色主题由 OTS_UI_THEME=dark 切换） ──
        {
            for (int category = 0; category < 6; category++)
            {
                var vm = new SystemSettingsViewModel(new OnlineTestRepository(factory));
                await vm.LoadAsync();
                vm.SelectedCategoryIndex = category;
                var page = new SystemSettingsPageView { DataContext = vm };
                string wideName = category == 0
                    ? "12-system-settings.png"
                    : $"12-system-settings-{category}.png";
                Render(page, Path.Combine(outDir, wideName), measureHeight: 900);
                Render(page, Path.Combine(outDir, $"12-system-settings-{category}-1024x600.png"),
                    measureHeight: 600, measureWidth: 1024);
            }
        }

        // ── 7. 设备运维页（真实设备服务 + Mock 硬件） ────────────────
        {
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var repo = new OnlineTestRepository(factory);
            await using var monitor = new DeviceHealthMonitor(hw, engine, repo);
            var backup = new DatabaseBackupService(factory);
            var config = new ConfigPackageService(factory);
            var diagnostics = new DiagnosticsExporter(repo, config, backup);

            using var vm = new DeviceOpsViewModel(repo, hw, engine, monitor, backup, diagnostics);
            var page = new DeviceOpsPageView();
            page.Bind(vm);
            await vm.ActivateAsync();
            Render(page, Path.Combine(outDir, "13-device-ops.png"), measureHeight: 1200);
            vm.PausePolling();
        }
        // 清理临时库；截图留在 Temp 供人工查看
        try { Directory.Delete(dbDir, recursive: true); } catch { /* 忽略 */ }
    }
    /// <summary>
    /// 元素级高倍渲染：整体截图看不清的细节（图标、箭头、小数点）用这个放大看。
    /// </summary>
    private static void RenderZoom(FrameworkElement element, string path, double scale = 3)
    {
        ApplyWindowInheritedDefaults(element);
        // 独立构造的控件还没进可视化树，需要先量一次，否则 ActualWidth/Height 都是 0。
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            element.Arrange(new Rect(0, 0, element.DesiredSize.Width, element.DesiredSize.Height));
        }
        element.UpdateLayout();
        double w = element.ActualWidth > 0 ? element.ActualWidth : element.DesiredSize.Width;
        double h = element.ActualHeight > 0 ? element.ActualHeight : element.DesiredSize.Height;

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>
    /// 离屏渲染拿到的只是窗口内容/页面，不在真实 Window 树里，App.xaml 的隐式 Window 样式
    /// （前景色 = Brush.TextPrimary）不会生效，未显式写 Foreground 的文字会退回黑色——
    /// 浅色主题看不出差别，深色主题下就成了深底黑字。渲染前把这份继承色补在根元素上。
    /// </summary>
    private static void ApplyWindowInheritedDefaults(FrameworkElement element)
    {
        if (Application.Current?.TryFindResource("Brush.TextPrimary") is Brush foreground
            && element.ReadLocalValue(TextElement.ForegroundProperty) == DependencyProperty.UnsetValue)
        {
            element.SetValue(TextElement.ForegroundProperty, foreground);
        }
    }

    private static void Render(FrameworkElement element, string path, double measureHeight = Height, double measureWidth = Width)
    {
        ApplyWindowInheritedDefaults(element);
        element.Measure(new Size(measureWidth, measureHeight));
        element.Arrange(new Rect(0, 0, measureWidth, measureHeight));
        element.UpdateLayout();

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(measureWidth), (int)Math.Ceiling(measureHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed class UiDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
