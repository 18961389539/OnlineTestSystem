using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        ? ui.RunAsync(CaptureAsync)
        : Task.CompletedTask;

    private static async Task CaptureAsync()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "ots-ui-snapshot");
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

            var page = new CalibrationDebugPageView();
            page.BindCalibrationForTests(vm);
            Render(page, Path.Combine(outDir, "06-calibration-preview-before.png"), measureHeight: 1200);

            vm.KOpenQ = 1.06;
            vm.KOpenPow = 0.94;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "07-calibration-preview-changed.png"), measureHeight: 1200);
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

        // ── 6. 系统设置页 ─────────────────────────────────────────
        {
            var vm = new SystemSettingsViewModel(new OnlineTestRepository(factory));
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            Render(page, Path.Combine(outDir, "12-system-settings.png"), measureHeight: 900);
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

        // ── 8. 用户与审计页（管理员视图） ───────────────────────────
        {
            var audit = new AuditService(factory);
            var accounts = new UserAccountService(factory, audit);
            var session = new SessionService();
            var logger = new AuditLogger(audit, session);

            var login = await accounts.LoginAsync("admin", "123456");
            if (login.Success) session.SignIn(login.User!);
            await audit.LogAsync("admin", "Administrator", AuditActions.Login, "session", detail: "UI snapshot");
            await accounts.CreateUserAsync("admin", "snapshot_operator", "Snapshot", UserRole.Operator, "Line#2026ok");
            int createdId = (await accounts.ListUsersAsync())
                .Single(x => x.UserName == "snapshot_operator").Id;
            await accounts.UpdateUserAsync("admin", createdId, "Snapshot", UserRole.Inspector, isActive: true);

            using var vm = new UsersAuditViewModel(
                accounts, audit, session, logger,
                new OnlineTestRepository(factory), new AuditIntegrityService(factory));
            await vm.ActivateAsync();
            var page = new UsersAuditPageView();
            page.Bind(vm);
            Render(page, Path.Combine(outDir, "14-users-audit.png"), measureHeight: 1200);

            // 表格列头与“最近登录”文案较小：按页面布局放大裁剪，避免单独 Arrange 改变列宽
            RenderCrop(page, Path.Combine(outDir, "14-users-table-zoom.png"),
                new Rect(20, 120, 1320, 240), scale: 2, measureHeight: 1200);

            // 审计日志页：同时覆盖摘要列与字段级前后值区域
            vm.SelectedTabIndex = 1;
            vm.SelectedEntry = vm.Entries.FirstOrDefault(x => x.Entry.Action == AuditActions.UpdateUser);
            Render(page, Path.Combine(outDir, "15-users-audit-tab.png"), measureHeight: 1200);
        }

        // 清理临时库；截图留在 Temp 供人工查看
        try { Directory.Delete(dbDir, recursive: true); } catch { /* 忽略 */ }
    }

    /// <summary>
    /// 按页面原有布局高倍渲染后裁剪：星号列宽的元素不能单独 Arrange，否则比例会失真。
    /// </summary>
    private static void RenderCrop(
        FrameworkElement element,
        string path,
        Rect logicalRect,
        double scale,
        double measureHeight = Height)
    {
        element.Measure(new Size(Width, measureHeight));
        element.Arrange(new Rect(0, 0, Width, measureHeight));
        element.UpdateLayout();

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(Width * scale), (int)Math.Ceiling(measureHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);

        var crop = new CroppedBitmap(bitmap, new Int32Rect(
            (int)Math.Ceiling(logicalRect.X * scale),
            (int)Math.Ceiling(logicalRect.Y * scale),
            (int)Math.Ceiling(logicalRect.Width * scale),
            (int)Math.Ceiling(logicalRect.Height * scale)));

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(crop));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>
    /// 元素级高倍渲染：整体截图看不清的细节（图标、箭头、小数点）用这个放大看。
    /// </summary>
    private static void RenderZoom(FrameworkElement element, string path, double scale = 3)
    {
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

    private static void Render(FrameworkElement element, string path, double measureHeight = Height)
    {
        element.Measure(new Size(Width, measureHeight));
        element.Arrange(new Rect(0, 0, Width, measureHeight));
        element.UpdateLayout();

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(Width), (int)Math.Ceiling(measureHeight), 96, 96, PixelFormats.Pbgra32);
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
