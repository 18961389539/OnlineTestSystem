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

    /// <summary>
    /// 可选 <c>OTS_UI_SNAPSHOT_WIDTH</c> / <c>OTS_UI_SNAPSHOT_HEIGHT</c>（如 1536×824，即本机 1920×1080@125% 的
    /// 工作区 DIP 尺寸）；不设时沿用 1360×820。
    /// </summary>
    private static double SnapshotDimension(string name, double fallback)
        => double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double value) && value > 0
            ? value
            : fallback;

    [Fact]
    public Task CaptureKeyScreens() => Enabled
        ? ui.RunAsync(CaptureWithScaleAsync)
        : Task.CompletedTask;

    /// <summary>
    /// 可选 <c>OTS_UI_SCALE</c>（如 1.1）按指定界面缩放渲染，<c>OTS_UI_THEME</c>（dark）按深色主题渲染，
    /// <c>OTS_UI_SNAPSHOT_WIDTH</c> / <c>OTS_UI_SNAPSHOT_HEIGHT</c> 指定视口（如本机工作区 1536×824），
    /// <c>OTS_UI_LANG</c>（en-US / de-DE / zh-CN）切换界面语言做多语言排版走查，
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
        string originalLanguage = DetectSnapshotLanguage(Application.Current!.Resources.MergedDictionaries);
        string? requestedLanguage = Environment.GetEnvironmentVariable("OTS_UI_LANG");
        bool switchedLanguage = requestedLanguage is "zh-CN" or "en-US" or "de-DE"
                                && !string.Equals(requestedLanguage, originalLanguage, StringComparison.OrdinalIgnoreCase);
        // 走查与真实 App.xaml 保持同一资源顺序：HandyControl 皮肤 + 控件模板先合并，应用主题与文案随后覆盖。
        // 否则截图里的 Button/ComboBox/DatePicker 会退回经典 Aero 外观，看不出深色主题下真实控件的配色。
        var dictionaries = Application.Current!.Resources.MergedDictionaries;
        if (switchedLanguage) App.ApplyLanguage(requestedLanguage!, persist: false);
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
            if (switchedLanguage) App.ApplyLanguage(originalLanguage, persist: false);
        }
    }

    private static string DetectSnapshotLanguage(IEnumerable<ResourceDictionary> dictionaries)
    {
        foreach (var dictionary in dictionaries)
        {
            string source = dictionary.Source?.OriginalString ?? string.Empty;
            if (source.Contains("Strings.en-US", StringComparison.OrdinalIgnoreCase)) return "en-US";
            if (source.Contains("Strings.de-DE", StringComparison.OrdinalIgnoreCase)) return "de-DE";
            if (source.Contains("Strings.zh-CN", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
        }
        return "zh-CN";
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

            // 展开高级参数：电池产品 / 环境与启动判据 / 仅测量模式开关等低频字段的排版走查
            vm.IsBasicAdvancedExpanded = true;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "03-models-advanced.png"), measureHeight: 1700);
            vm.IsBasicAdvancedExpanded = false;

            vm.LegacyDivideMaxHBy3 = false;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "04-models-customized.png"), measureHeight: 1600);

            // 折叠区放大：箭头图标与徽标在这个尺寸下才能判断清不清楚
            if (page.FindName("CaliberSection") is FrameworkElement section)
                RenderZoom(section, Path.Combine(outDir, "08-caliber-section-zoom.png"));
        }

        // ── 3. 质量页：六个页签（真实统计 + 真实服务，含懒加载分析） ─────────
        {
            var repo = new OnlineTestRepository(factory);
            var statsService = new QualityStatisticsService(factory);
            using var vm = new QualityStatsViewModel(
                repo, statsService,
                new QualityAlertService(factory),
                audit: null,
                new QualityInsightService(factory),
                new QualityAdvancedAnalysisService(factory),
                new QualitySpcService(factory));
            await vm.ActivateAsync();
            await vm.ScanAlertsCommand.ExecuteAsync(null);
            await vm.LoadComparisonCommand.ExecuteAsync(null);

            // 注意：首帧测量前不要提前泵 Dispatcher/对未挂载页面 UpdateLayout，
            // 否则离屏场景下含星号列的 DataGrid 可能按 20px 默认列宽完成首次布局（真实窗口有宿主不会走这条路径）。
            var page = new QualityStatsPageView { DataContext = vm };
            string[] tabNames = ["conclusion", "alerts", "capability", "insights", "advanced", "spc"];
            for (int tab = 0; tab < tabNames.Length; tab++)
            {
                // 演示库没有真实设备数据，预警 / 过程能力页签默认是空态；走查时注入合成的非空行，
                // 专门验证表格、长规则文案、状态徽标与 110% 缩放下的列宽（不影响其它页签的真实结果）。
                if (tab == 1)
                {
                    var now = DateTime.Now;
                    vm.ApplyAlerts(
                    [
                        new QualityAlert
                        {
                            Id = 9001, AlertKey = "ContinuousShift|C3003-B2|Q", Kind = QualityAlertKind.ContinuousShift,
                            Severity = QualityAlertSeverity.Critical, Status = QualityAlertStatus.Open,
                            ModelName = "C3003-B2", ItemKey = QualityStatisticsKeys.ItemFlow, Unit = "L/s",
                            RuleKey = QualityAlertRules.RunShift, DetectedAt = now.AddHours(-2), LastSeenAt = now.AddMinutes(-4),
                            WindowStart = now.AddHours(-3), WindowEnd = now.AddMinutes(-4), SampleCount = 18, ViolationCount = 8,
                            CenterLine = 60.5, Ucl = 63.2, Lcl = 57.8
                        },
                        new QualityAlert
                        {
                            Id = 9002, AlertKey = "NgSpike|C3003-B2|", Kind = QualityAlertKind.NgSpike,
                            Severity = QualityAlertSeverity.Warning, Status = QualityAlertStatus.Open,
                            ModelName = "C3003-B2", RuleKey = QualityAlertRules.NgRun, DetectedAt = now.AddMinutes(-42), LastSeenAt = now.AddMinutes(-30),
                            WindowStart = now.AddMinutes(-52), WindowEnd = now.AddMinutes(-30), SampleCount = 12, ViolationCount = 3
                        },
                        new QualityAlert
                        {
                            Id = 9003, AlertKey = "VolatilitySpike|C3003-B3|OpenPower", Kind = QualityAlertKind.VolatilitySpike,
                            Severity = QualityAlertSeverity.Warning, Status = QualityAlertStatus.Acknowledged,
                            ModelName = "C3003-B3", ItemKey = QualityStatisticsKeys.ItemPower, Unit = "W",
                            RuleKey = QualityAlertRules.MovingRange, DetectedAt = now.AddHours(-5), LastSeenAt = now.AddHours(-4),
                            WindowStart = now.AddHours(-6), WindowEnd = now.AddHours(-4), SampleCount = 16, ViolationCount = 2,
                            AcknowledgedBy = "PT", AcknowledgedAt = now.AddHours(-3), Disposition = "已通知工艺复核供电电压",
                            CenterLine = 790, Ucl = 860, Lcl = 720
                        }
                    ], new QualityAlertSummary(1, 1, 1, 3));
                }
                if (tab == 2)
                {
                    vm.ApplyCapabilityLayer(
                    [
                        new CapabilityRow("C3003-B2", QualityStatisticsKeys.ItemFlow, 80, 60.2, 1.1, 0.9, 50, 70, 1.65, 1.52, 1.58, 1.46, true, "L/s", DateTime.Today.AddDays(-6), "SPEC-1"),
                        new CapabilityRow("C3003-B2", QualityStatisticsKeys.ItemPower, 54, 790, 22, 19.5, 700, 900, 1.42, 1.22, 1.36, 1.18, true, "W", DateTime.Today.AddDays(-6), "SPEC-1"),
                        new CapabilityRow("C3003-B2", QualityStatisticsKeys.ItemCurrent, 12, 3.8, 0.35, 0.3, 2, 6, 0.96, 0.85, 0.92, 0.81, false, "A", DateTime.Today.AddDays(-6), "SPEC-1"),
                        new CapabilityRow("C3003-B3", QualityStatisticsKeys.ItemVacuum, 64, 30.5, 2.0, 1.8, 20, 40, 1.1, 1.01, 1.05, 0.97, true, "kPa", DateTime.Today.AddDays(-3), "SPEC-2")
                    ]);
                }
                vm.SelectedTabIndex = tab;
                if (tab == 3 && vm.Insights != null) await vm.Insights.EnsureLoadedAsync();
                if (tab == 4 && vm.Advanced != null) await vm.Advanced.EnsureLoadedAsync();
                if (tab == 5 && vm.Spc != null) await vm.Spc.EnsureLoadedAsync();
                string name = tab == 0 ? "05-quality-conclusion.png" : $"05-quality-{tabNames[tab]}.png";
                double height = tab is 3 or 4 ? 1900 : tab == 0 ? 1200 : 900;
                Render(page, Path.Combine(outDir, name), measureHeight: height);
            }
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

            // 另两个页签：核查与比对 / 设备间传递
            vm.SelectedSectionIndex = 1;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "06-calibration-verification.png"), measureHeight: 1200);
            vm.SelectedSectionIndex = 2;
            page.UpdateLayout();
            Render(page, Path.Combine(outDir, "06-calibration-transfer.png"), measureHeight: 1200);
            vm.SelectedSectionIndex = 0;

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

            // 展开单台详情：420px 侧栏里的曲线、步骤稳定表、质量样本表在 110% 缩放下不能挤成竖条
            vm.SelectedRow = vm.RecordView.OfType<HistoryRecordRow>()
                                 .FirstOrDefault(r => string.Equals(r.TestValue, "NG", StringComparison.OrdinalIgnoreCase))
                             ?? vm.RecordView.OfType<HistoryRecordRow>().FirstOrDefault();
            await vm.OpenDetailCommand.ExecuteAsync(null);
            Render(page, Path.Combine(outDir, "11-history-detail.png"), measureHeight: 900);
            vm.CloseDetailCommand.Execute(null);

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
            await vm.RefreshAllCommand.ExecuteAsync(null);
            string[] opsTabs = ["events", "maintenance", "logs", "settings", "demo"];
            var tabs = (TabControl)page.FindName("OpsTabs");
            for (int tab = 0; tab < opsTabs.Length; tab++)
            {
                tabs.SelectedIndex = tab;
                page.UpdateLayout();
                Render(page, Path.Combine(outDir, tab == 0 ? "13-device-ops.png" : $"13-device-ops-{opsTabs[tab]}.png"),
                    measureHeight: 900);
            }
            vm.PausePolling();
        }

        // ── 8. 次级窗口与对话框：帮助、历史查询、条码/补录、页面说明、确认框、报告中心 ──
        {
            var help = new HelpWindow();
            help.SelectPage(0);
            Render((FrameworkElement)help.Content, Path.Combine(outDir, "16-help-window.png"),
                measureHeight: 800, measureWidth: 1220);

            var historyVm = new HistoryQueryViewModel(
                new OnlineTestRepository(factory), new ExcelReportExporter());
            historyVm.Keyword = "DEMO";
            await historyVm.QueryCommand.ExecuteAsync(null);
            var historyWindow = new HistoryQueryWindow(historyVm);
            Render((FrameworkElement)historyWindow.Content, Path.Combine(outDir, "17-history-query-window.png"),
                measureHeight: 760, measureWidth: 1120);

            var barcode = new BarcodeInputWindow();
            Render((FrameworkElement)barcode.Content, Path.Combine(outDir, "18-barcode-window.png"),
                measureHeight: 290, measureWidth: 450);

            var manual = new ManualElectricInputWindow();
            manual.VoltageBox.Text = "220";
            manual.CurrentBox.Text = "3.5";
            manual.PowerFactorBox.Text = "0.92";
            Render((FrameworkElement)manual.Content, Path.Combine(outDir, "19-manual-electric-window.png"),
                measureHeight: 430, measureWidth: 460);

            var guide = new PageGuideWindow();
            guide.Apply(Loc.T("HelpHistoryBody", "History page guide"), 1, Loc.T("NavHistory", "History"));
            Render((FrameworkElement)guide.Content, Path.Combine(outDir, "20-page-guide-window.png"),
                measureHeight: 600, measureWidth: 820);

            var dialog = new ModernDialogWindow(
                "确认要删除选中的 3 条配方记录吗？此操作不可撤销。",
                Loc.T("TitleConfirm", "Confirm"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);
            Render((FrameworkElement)dialog.Content, Path.Combine(outDir, "21-modern-dialog.png"),
                measureHeight: 255, measureWidth: 440);

            var reportService = new ProfessionalReportService(factory);
            var pdfGenerator = new ProfessionalPdfReportGenerator();
            var reportCenter = new ReportCenterWindow(reportService, pdfGenerator);
            Render((FrameworkElement)reportCenter.Content, Path.Combine(outDir, "22-report-center-window.png"),
                measureHeight: 820, measureWidth: 980);
            // FAT 模板展开可编辑验收表（DataGrid 含状态下拉 + 备注列），单独走查 110% 下是否被挤出窗口
            var reportCenterFat = new ReportCenterWindow(reportService, pdfGenerator,
                initialKind: ReportTemplateKind.FAT);
            Render((FrameworkElement)reportCenterFat.Content, Path.Combine(outDir, "22-report-center-fat.png"),
                measureHeight: 900, measureWidth: 980);
        }

        // ── 9. 数据库维护中心：概览 / 备份与恢复演练 / 归档 三个页签 ──
        {
            var repo = new OnlineTestRepository(factory);
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var backup = new DatabaseBackupService(factory);
            var archive = new DatabaseArchiveService(factory, backup, Path.Combine(dbDir, "archives"));
            var integrity = new DatabaseIntegrityService(factory);
            var state = new MaintenanceStateStore(Path.Combine(dbDir, "maintenance.json"));
            var pending = new PendingResultStore(Path.Combine(dbDir, "pending"));
            var disk = new DiskSpaceGuard(factory, pending);
            var vm = new DatabaseMaintenanceViewModel(
                repo, backup, archive, integrity, state, disk, engine, new DatabaseRestoreService());
            await vm.ActivateAsync();
            var page = new DatabaseMaintenancePageView();
            page.Bind(vm);
            var tabs = (TabControl)page.FindName("MaintTabs");
            string[] maintTabs = ["overview", "backup", "archive"];
            for (int tab = 0; tab < maintTabs.Length; tab++)
            {
                tabs.SelectedIndex = tab;
                Render(page, Path.Combine(outDir, $"{23 + tab}-database-maintenance-{maintTabs[tab]}.png"),
                    measureHeight: 900);
            }
        }

        // ── 10. 配置包 / 配方变更确认 / 双配方对比 / 配方历史 / 单台详情窗口 ──
        {
            var configPreview = new ConfigPackagePreview(
                SourceMachine: "OPS-PC-01",
                CreatedAt: new DateTime(2027, 1, 1, 10, 30, 0),
                AppVersion: "1.4.2",
                Note: "年度保养前导出备份",
                NewModels: ["C3003-B5", "C3003-B6"],
                UpdatedModels: ["C3003-B3"],
                CalibrationCount: 3,
                Warnings: ["CfgWarnVersionDiff"]);
            var configWindow = new ConfigPackageWindow(configPreview);
            Render((FrameworkElement)configWindow.Content, Path.Combine(outDir, "26-config-package-window.png"),
                measureHeight: 520, measureWidth: 660);

            RecipeChange[] changes =
            [
                new("步骤限值", "全开测试 / 功率上限", "800", "850", "提升 50 W"),
                new("测试口径", "风量单位", "L/s", "m³/min", ""),
                new("条码", "SN 比对", "关闭", "开启", "按客户要求启用"),
                new("试验电压（全局）", "试验电压", "220", "230", "")
            ];
            var changeWindow = new RecipeChangeListWindow(
                "保存配方变更确认", "共 4 项变更，保存后主测试台立即按新参数判定。", changes);
            Render((FrameworkElement)changeWindow.Content, Path.Combine(outDir, "27-recipe-change-window.png"),
                measureHeight: 480, measureWidth: 680);

            var models = await new OnlineTestRepository(factory).GetAllModelsAsync();
            var compareWindow = new RecipeCompareWindow(
                models,
                models.FirstOrDefault()?.ModelName,
                models.Skip(1).FirstOrDefault()?.ModelName);
            Render((FrameworkElement)compareWindow.Content, Path.Combine(outDir, "28-recipe-compare-window.png"),
                measureHeight: 560, measureWidth: 780);

            var historyEntries = models.Take(2)
                .Select((model, index) => new RecipeHistoryEntry(
                    DateTime.Now.AddDays(-index * 3), index == 0 ? "PT" : "admin", 2 + index, model))
                .ToList();
            var historyWindow = new RecipeHistoryWindow(
                models.FirstOrDefault()?.ModelName ?? "C3003-B3", historyEntries, _ => true);
            Render((FrameworkElement)historyWindow.Content, Path.Combine(outDir, "29-recipe-history-window.png"),
                measureHeight: 460, measureWidth: 620);

            TestRecord? detailRecord;
            await using (var db = await factory.CreateDbContextAsync())
            {
                detailRecord = await db.TestRecords.AsNoTracking()
                    .Where(x => x.Sn.StartsWith("DEMO-"))
                    .OrderByDescending(x => x.AddTime)
                    .FirstOrDefaultAsync();
            }
            if (detailRecord != null)
            {
                var detailVm = new HistoryDetailViewModel(new OnlineTestRepository(factory));
                await detailVm.LoadAsync(detailRecord);
                var detailWindow = new RecordDetailWindow(detailVm, detailRecord);
                Render((FrameworkElement)detailWindow.Content, Path.Combine(outDir, "30-record-detail-window.png"),
                    measureHeight: 640, measureWidth: 490);
            }

            // 型号参考值（从最近 50 台实测记录统计 Min/Mean/Max/σ）
            var referenceReport = await new ModelReferenceDataService(factory)
                .BuildAsync(models.FirstOrDefault()?.ModelName ?? "C3003-B3", 50);
            var referenceWindow = new ModelReferenceWindow(referenceReport.ModelName, referenceReport, _ => 0);
            Render((FrameworkElement)referenceWindow.Content, Path.Combine(outDir, "31-model-reference-window.png"),
                measureHeight: 560, measureWidth: 820);

            if (detailRecord != null)
            {
                var labelPrinter = new LabelPrintService();
                var labelOptions = new LabelOptions("ZDesigner ZD220", 60, 40);
                var labelDocument = labelPrinter.BuildDocument(detailRecord, labelOptions);
                var labelWindow = new LabelPreviewWindow(labelDocument, labelPrinter, labelOptions);
                Render((FrameworkElement)labelWindow.Content, Path.Combine(outDir, "32-label-preview-window.png"),
                    measureHeight: 480, measureWidth: 580);
            }

            var splash = new SplashWindow();
            Render((FrameworkElement)splash.Content, Path.Combine(outDir, "33-splash-window.png"),
                measureHeight: 360, measureWidth: 560);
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
        FillSnapshotBackground(bitmap, w, h);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>
    /// 离屏渲染的透明区域（页面/内容间的间隙、卡片之外）默认是纯黑，深色下容易与真实缺陷混淆。
    /// 先铺一层当前主题的窗口背景，截图才与真机窗口一致。
    /// </summary>
    private static void FillSnapshotBackground(RenderTargetBitmap bitmap, double width, double height)
    {
        Brush background = Application.Current?.TryFindResource("Brush.WindowBackground") as Brush ?? Brushes.White;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
        bitmap.Render(visual);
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

    private static void Render(FrameworkElement element, string path, double? measureHeight = null, double? measureWidth = null)
    {
        double width = measureWidth ?? SnapshotDimension("OTS_UI_SNAPSHOT_WIDTH", Width);
        double height = measureHeight ?? SnapshotDimension("OTS_UI_SNAPSHOT_HEIGHT", Height);
        ApplyWindowInheritedDefaults(element);
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        // 离屏渲染不会触发真实窗口的 Loaded 事件；手动套用运行期在 DataGrid 加载时应用的可见滚动条样式。
        ScrollBarAssistant.Apply(element);
        element.UpdateLayout();

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
        FillSnapshotBackground(bitmap, width, height);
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
