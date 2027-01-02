using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 主操作卡「开始测试」按钮的端到端接线：WaitingStart 下按钮可见、可用且绑定 StartTestCommand，
/// 点击（ButtonBase.OnClick，与真实鼠标/触摸一致的入口）后必须经统一启动入口进入测试流程。
/// 使用测试专用模拟硬件，不访问真实串口/IO。
/// </summary>
[Collection(WpfCollection.Name)]
public class StartTestButtonFlowTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task ClickingStartTestButton_WhenWaitingStart_StartsTestFlow()
        => ui.RunAsync(async () =>
        {
            await using var env = await TestEnv.CreateAsync();
            using var services = new ServiceCollection().BuildServiceProvider();
            var window = new MainWindow(env.Vm, services);
            try
            {
                env.Engine.StartMonitor();
                await WaitUntilAsync(() => env.Vm.CurrentPhase == TestPhase.WaitingStart,
                    "engine monitor must enter WaitingStart");

                var button = Assert.IsType<Button>(window.FindName("BtnStartTest"));
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.True(button.IsEnabled);
                Assert.True(env.Vm.CanStartTest);
                Assert.Same(env.Vm.StartTestCommand, button.Command);

                // 与真实点击相同：ButtonBase.OnClick 触发 Click 事件并执行绑定的 Command。
                typeof(ButtonBase)
                    .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(button, null);

                await WaitUntilAsync(() => env.Engine.IsTesting,
                    "clicking the start test button must start the test flow");
                await WaitUntilAsync(() => env.Vm.IsTesting, "UI must reflect the started test");
                Assert.NotEqual(TestPhase.WaitingStart, env.Vm.CurrentPhase);
                Assert.True(env.Engine.CurrentSnapshot.TotalSteps > 0);
            }
            finally
            {
                await env.Engine.StopMonitorAsync();
            }
        });

    private static Task FlushUiAsync() => Application.Current.Dispatcher
        .InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private static async Task WaitUntilAsync(Func<bool> condition, string because, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        while (DateTime.UtcNow < deadline)
        {
            await FlushUiAsync();
            if (condition()) return;
            await Task.Delay(20);
        }
        await FlushUiAsync();
        Assert.True(condition(), $"Timed out waiting for: {because}");
    }

    private sealed class TestEnv : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TestEnv(SqliteConnection connection, HardwareManager hw, TestEngine engine, MainViewModel vm)
        {
            _connection = connection;
            Hw = hw;
            Engine = engine;
            Vm = vm;
        }

        public HardwareManager Hw { get; }
        public TestEngine Engine { get; }
        public MainViewModel Vm { get; }

        public static async Task<TestEnv> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var factory = new TestDbFactory(options);
            await using (var db = await factory.CreateDbContextAsync())
                await DatabaseInitializer.InitializeAsync(db);

            var repo = new OnlineTestRepository(factory);
            var model = await repo.GetActiveModelAsync();
            model.UseBarcode = false;
            await repo.SaveOrUpdateModelAsync(model);

            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            settings.EnableStandbyProductDetection = false;
            await repo.SaveRuntimeSettingsAsync(settings);

            var hw = new HardwareManager();
            await hw.ApplySettingsAsync(settings, settings.TestVoltage);
            var engine = new TestEngine(
                hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(repo, hw, engine);
            await vm.ReloadConfigurationAsync();

            return new TestEnv(connection, hw, engine, vm);
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.DisposeAsync();
            await Hw.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
