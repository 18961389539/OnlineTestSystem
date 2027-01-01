using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 扫码自动开测：录入的 SN 通过配方校验（条码正则 + SN 比对）且工位处于可启动状态时，
/// 确认条码即自动走统一启动入口开测；不合格 SN 不启动并给出条码不合格提示。
/// </summary>
[Collection(WpfCollection.Name)]
public class BarcodeAutoStartTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task ValidSnConfirmed_WhenWaitingStart_AutoStartsTestFlow()
        => ui.RunAsync(async () =>
        {
            await using var env = await TempEnv.CreateAsync(model =>
            {
                model.UseBarcode = true;
                model.BarcodePattern = "^SN\\d{4}$";
            });
            try
            {
                Assert.True(env.Vm.UseBarcode);

                env.Engine.StartMonitor();
                await WaitUntilAsync(() => env.Vm.CurrentPhase == TestPhase.WaitingStart,
                    "engine monitor must enter WaitingStart");
                Assert.False(env.Vm.CanStartTest); // 尚未扫码：即使监控就绪也不可用

                env.Vm.BarcodeInput = "SN1234";
                Assert.True(env.Vm.ConfirmBarcodeInput());

                await WaitUntilAsync(() => env.Engine.IsTesting,
                    "confirming a valid SN must automatically start the test flow");
                await WaitUntilAsync(() => env.Vm.IsTesting, "UI must reflect the auto-started test");
                Assert.True(env.Vm.IsBarcodeConfirmed);
                Assert.NotEqual(TestPhase.WaitingStart, env.Engine.CurrentSnapshot.Phase);
            }
            finally
            {
                await env.Engine.StopMonitorAsync();
            }
        });

    [Fact]
    public Task InvalidSnConfirmed_DoesNotAutoStart_AndShowsInvalidBarcodeState()
        => ui.RunAsync(async () =>
        {
            await using var env = await TempEnv.CreateAsync(model =>
            {
                model.UseBarcode = true;
                model.BarcodePattern = "^SN[0-9A-Z]+$";
                model.BarcodeMatchEnabled = true;
                model.BarcodeMatchText = "LOVE";
            });
            try
            {
                env.Engine.StartMonitor();
                await WaitUntilAsync(() => env.Vm.CurrentPhase == TestPhase.WaitingStart,
                    "engine monitor must enter WaitingStart");

                // 含必含子串但正则不通过：不启动，并给出条码格式不合格提示。
                env.Vm.BarcodeInput = "SNLOVE-1";
                Assert.True(env.Vm.ConfirmBarcodeInput());
                await Task.Delay(300);
                await FlushUiAsync();
                Assert.False(env.Engine.IsTesting);
                Assert.False(env.Vm.IsTesting);
                Assert.Equal(TestPhase.WaitingStart, env.Engine.CurrentSnapshot.Phase);
                Assert.False(env.Vm.CanStartTest);
                Assert.Equal("条码格式不符合规则", env.Vm.BarcodeStatusText);
                Assert.Equal("条码不合格", env.Vm.OperatorActionStateText);
                Assert.Equal("条码不合格，请重新扫码", env.Vm.OperatorActionTitle);

                // 正则通过但不含 SN 必含子串：同样不自动开测。
                env.Vm.BarcodeInput = "SN2026";
                Assert.True(env.Vm.ConfirmBarcodeInput());
                await Task.Delay(300);
                await FlushUiAsync();
                Assert.False(env.Engine.IsTesting);
                Assert.False(env.Vm.CanStartTest);
                Assert.Equal("SN 不含必含字符串", env.Vm.BarcodeStatusText);
            }
            finally
            {
                await env.Engine.StopMonitorAsync();
            }
        });

    [Fact]
    public Task ValidMatchRuleSn_WithMatchingPattern_AutoStarts()
        => ui.RunAsync(async () =>
        {
            await using var env = await TempEnv.CreateAsync(model =>
            {
                model.UseBarcode = true;
                model.BarcodePattern = "^SN[0-9A-Z]+$";
                model.BarcodeMatchEnabled = true;
                model.BarcodeMatchText = "love";
            });
            try
            {
                env.Engine.StartMonitor();
                await WaitUntilAsync(() => env.Vm.CurrentPhase == TestPhase.WaitingStart,
                    "engine monitor must enter WaitingStart");

                env.Vm.BarcodeInput = "SN2026"; // 符合正则，但不含 love
                Assert.True(env.Vm.ConfirmBarcodeInput());
                await Task.Delay(300);
                await FlushUiAsync();
                Assert.False(env.Engine.IsTesting);
                Assert.Equal("SN 不含必含字符串", env.Vm.BarcodeStatusText);

                env.Vm.BarcodeInput = "SNILOVEYOU2026"; // 正则 + SN 比对同时满足（不区分大小写）
                Assert.True(env.Vm.ConfirmBarcodeInput());
                await WaitUntilAsync(() => env.Engine.IsTesting,
                    "a valid SN satisfying both pattern and match rule must auto-start");
            }
            finally
            {
                await env.Engine.StopMonitorAsync();
            }
        });

    [Fact]
    public Task ValidSnConfirmed_WhenMonitorNotRunning_DoesNotStartOrThrow()
        => ui.RunAsync(async () =>
        {
            await using var env = await TempEnv.CreateAsync(model => model.UseBarcode = true);
            // 未启动监控（Phase 非 WaitingStart）：确认条码只完成录入，不触发启动。
            env.Vm.BarcodeInput = "SN1234";
            Assert.True(env.Vm.ConfirmBarcodeInput());
            await Task.Delay(200);
            await FlushUiAsync();
            Assert.False(env.Engine.IsTesting);
            Assert.False(env.Vm.IsTesting);
            Assert.True(env.Vm.IsBarcodeConfirmed);
        });

    [Fact]
    public Task StandbyDetectionEnabled_ValidSnConfirm_OnlyRegistersAndWaitsForProductInsertion()
        => ui.RunAsync(async () =>
        {
            await using var env = await TempEnv.CreateAsync(
                model =>
                {
                    model.UseBarcode = true;
                    model.BarcodePattern = "^SN\\d{4}$";
                },
                settings => settings.EnableStandbyProductDetection = true);
            try
            {
                env.Engine.StartMonitor();
                await WaitUntilAsync(() => env.Vm.CurrentPhase == TestPhase.WaitingStart,
                    "engine monitor must enter WaitingStart");
                await WaitUntilAsync(
                    () => env.Hw.MockState.IsOutputOn(env.Hw.MockState.IoMap.AcSupply)
                          && env.Hw.MockState.AcOutputOn,
                    "standby detection must close the AC relay and turn the AC source on");

                // 模拟空插座（无产品电流）：待机供电仍在，但电表电流为 0。
                env.Hw.MockState.CleanerPoweredOn = false;
                await Task.Delay(500);

                env.Vm.BarcodeInput = "SN1234";
                Assert.True(env.Vm.ConfirmBarcodeInput());
                await Task.Delay(700);
                await FlushUiAsync();

                // 启用待机检测后扫码只登记并确认 SN，不立即开测；等检测到产品电流才自动开测。
                Assert.True(env.Vm.IsBarcodeConfirmed);
                Assert.False(env.Engine.IsTesting);

                env.Hw.MockState.CleanerPoweredOn = true;
                await WaitUntilAsync(() => env.Engine.IsTesting,
                    "inserting a product with a confirmed valid SN must auto-start the test");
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
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            await FlushUiAsync();
            if (condition()) return;
            await Task.Delay(20);
        }
        await FlushUiAsync();
        Assert.True(condition(), $"Timed out waiting for: {because}");
    }

    private sealed class TempEnv : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TempEnv(SqliteConnection connection, HardwareManager hw, TestEngine engine, MainViewModel vm)
        {
            _connection = connection;
            Hw = hw;
            Engine = engine;
            Vm = vm;
        }

        public HardwareManager Hw { get; }
        public TestEngine Engine { get; }
        public MainViewModel Vm { get; }

        public static async Task<TempEnv> CreateAsync(
            Action<VacuumModelSetting> customizeModel,
            Action<AppRuntimeSettings>? customizeSettings = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var factory = new TestDbFactory(options);
            await using (var db = await factory.CreateDbContextAsync())
                await DatabaseInitializer.InitializeAsync(db);

            var repo = new OnlineTestRepository(factory);
            var model = await repo.GetActiveModelAsync();
            customizeModel(model);
            await repo.SaveOrUpdateModelAsync(model);

            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            customizeSettings?.Invoke(settings);
            await repo.SaveRuntimeSettingsAsync(settings);

            var hw = new HardwareManager();
            await hw.ApplySettingsAsync(settings, settings.TestVoltage);
            var engine = new TestEngine(
                hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(repo, hw, engine);
            await vm.ReloadConfigurationAsync();

            return new TempEnv(connection, hw, engine, vm);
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
