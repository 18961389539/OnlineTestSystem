using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 主窗口冷启动优化验收：8 个功能页控件不随主窗口一次性构造，
/// 首次导航到某页时才实例化并挂到对应 Host，之后复用同一实例。
/// 首屏测试台（判定条、测量区、操作卡）保持立即可用。
/// </summary>
[Collection(WpfCollection.Name)]
public class LazyPageInstantiationTests(WpfDispatcherFixture ui)
{
    private static readonly string[] FeatureHostNames =
    [
        "HistoryHost", "ModelSettingsHost", "CalibrationHost", "DeviceDebugHost",
        "SystemSettingsHost", "DeviceOpsHost", "DatabaseMaintenanceHost", "QualityHost"
    ];

    [Fact]
    public Task MainWindow_ColdStart_DoesNotInstantiateFeaturePages()
        => ui.RunAsync(async () =>
        {
            var (window, vm, _, _) = CreateWindow();
            try
            {
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(1536, 824));
                content.Arrange(new Rect(0, 0, 1536, 824));
                content.UpdateLayout();

                foreach (string hostName in FeatureHostNames)
                {
                    var host = Assert.IsType<Grid>(window.FindName(hostName));
                    Assert.Empty(host.Children);
                }

                // 首屏测试台保持立即可用。
                Assert.Equal(WorkbenchPage.TestBench, vm.CurrentPage);
                Assert.NotNull(window.FindName("VerdictBar"));
                Assert.NotNull(window.FindName("MeasurementScrollViewer"));
                Assert.NotNull(window.FindName("OperatorActionCard"));
                // 触摸屏切页等待遮罩默认隐藏，不参与首屏布局。
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(window.FindName("NavBusyOverlay")).Visibility);
                await Task.CompletedTask;
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public Task FirstNavigation_BuildsPageOnDemand_AndReusesIt()
        => ui.RunAsync(async () =>
        {
            var (window, vm, _, _) = CreateWindow();
            try
            {
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(1536, 824));
                content.Arrange(new Rect(0, 0, 1536, 824));
                content.UpdateLayout();

                var historyHost = Assert.IsType<Grid>(window.FindName("HistoryHost"));
                Assert.Empty(historyHost.Children);

                var navHistory = Assert.IsType<Button>(window.FindName("NavHistoryButton"));
                navHistory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => vm.CurrentPage == WorkbenchPage.History, TimeSpan.FromSeconds(5));
                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                var page = Assert.Single(historyHost.Children.OfType<HistoryPageView>());
                Assert.IsType<HistoryQueryViewModel>(page.DataContext);
                // 未访问过的页面仍然保持未实例化。
                Assert.Empty(Assert.IsType<Grid>(window.FindName("QualityHost")).Children);
                Assert.Empty(Assert.IsType<Grid>(window.FindName("ModelSettingsHost")).Children);

                // 离开再回来：复用同一页面实例，不重复构造。
                var navTestBench = Assert.IsType<Button>(window.FindName("NavTestBenchButton"));
                navTestBench.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => vm.CurrentPage == WorkbenchPage.TestBench, TimeSpan.FromSeconds(5));

                navHistory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => vm.CurrentPage == WorkbenchPage.History, TimeSpan.FromSeconds(5));
                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.Same(page, Assert.Single(historyHost.Children));
                // 切页完成后等待遮罩必须收起，不能停留挡住触摸操作。
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(window.FindName("NavBusyOverlay")).Visibility);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public Task NavBusyOverlay_ShowsTargetPageNameAndHides()
        => ui.RunAsync(async () =>
        {
            var (window, _, _, _) = CreateWindow();
            try
            {
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(1536, 824));
                content.Arrange(new Rect(0, 0, 1536, 824));
                content.UpdateLayout();

                var overlay = Assert.IsType<Border>(window.FindName("NavBusyOverlay"));
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);

                window.ShowNavigationBusy(WorkbenchPage.DeviceDebug);
                Assert.Equal(Visibility.Visible, overlay.Visibility);
                var title = Assert.IsType<TextBlock>(window.FindName("NavBusyTitle"));
                Assert.Contains(Loc.T("NavDeviceDebug", "调试"), title.Text);
                Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<TextBlock>(window.FindName("NavBusyDetail")).Text));

                window.HideNavigationBusy();
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                await Task.CompletedTask;
            }
            finally
            {
                window.Close();
            }
        });

    private static (MainWindow Window, MainViewModel Vm, FakeViewFactory Views, OnlineTestRepository Repo) CreateWindow()
    {
        var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
        var repo = new OnlineTestRepository(factory);
        var hw = new HardwareManager();
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var vm = new MainViewModel(repo, hw, engine);
        var views = new FakeViewFactory(repo);
        var window = new MainWindow(vm, views);
        return (window, vm, views, repo);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Condition not met within {timeout.TotalMilliseconds:0}ms.");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// 只提供 History 页所需的 ViewModel；其它页面应保持未访问，若被提前解析直接抛错暴露回归。
    /// </summary>
    private sealed class FakeViewFactory(OnlineTestRepository repo) : IViewFactory
    {
        public AuditLogger? Audit => null;
        public ApplicationLifetimeService? Lifetime => null;
        public LabelPrintService LabelPrinter => throw new NotSupportedException("not used");
        public OnlineTestRepository Repository { get; } = repo;
        public TestReportDataBuilder? ReportBuilder => null;
        public HistoryQueryViewModel History { get; } = new(repo, new ExcelReportExporter());
        public CalibrationViewModel Calibration => throw new NotSupportedException("page must stay lazy");
        public DeviceDebugViewModel DeviceDebug => throw new NotSupportedException("page must stay lazy");
        public DeviceOpsViewModel DeviceOps => throw new NotSupportedException("page must stay lazy");
        public DatabaseMaintenanceViewModel DatabaseMaintenance => throw new NotSupportedException("page must stay lazy");
        public QualityStatsViewModel QualityStats => throw new NotSupportedException("page must stay lazy");
        public ModelSettingsViewModel ModelSettings => throw new NotSupportedException("page must stay lazy");
        public SystemSettingsViewModel SystemSettings => throw new NotSupportedException("page must stay lazy");
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
