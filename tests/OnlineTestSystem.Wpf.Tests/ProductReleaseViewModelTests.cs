using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
/// MainViewModel 四维放行验收：真实 SQLite 写入失败、手动重试补存、模拟模式、自定义策略与四维徽标。
/// </summary>
[Collection(WpfCollection.Name)]
public class ProductReleaseViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task DbWriteFailure_BlocksRelease_ThenManualRetrySavesAndReleases()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var interceptor = new ToggleRecordFailureInterceptor();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).AddInterceptors(interceptor).Options);
            await using (var db = factory.CreateDbContext())
                await db.Database.EnsureCreatedAsync();

            string pendingDir = Path.Combine(Path.GetTempPath(), $"ots_release_pending_{Guid.NewGuid():N}");
            Directory.CreateDirectory(pendingDir);
            try
            {
                var repo = new OnlineTestRepository(factory);
                var pendingStore = new PendingTestRecordStore(pendingDir);
                await using var hw = new HardwareManager();
                await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);

                var model = BuildWideVacModel();
                model.UseBarcode = true;
                var settings = new AppRuntimeSettings
                {
                    UseMockHardware = false,
                    EnablePowerSupply = true,
                    EnableAcPowerSource = true
                };
                var calA = new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 };
                var calB = new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 };

                var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
                engine.UpdateConfiguration(model, settings, calA, calB);

                var vm = new MainViewModel(repo, hw, engine, pendingStore: pendingStore)
                {
                    IsMockMode = false,
                    UseBarcode = true,
                    BarcodeInput = "SN-RELEASE-1"
                };
                vm.ActiveModel.UseBarcode = true;
                Assert.True(vm.ConfirmBarcodeInput());

                interceptor.FailRecordWrites = true;
                hw.MockState.CleanerPoweredOn = true;
                var failedRecord = await engine.RunSingleTestSequenceAsync(
                    new ElectricReading(220, 3.45, 690, 50),
                    new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
                await FlushUiAsync();

                Assert.NotNull(failedRecord);
                // 四维各自独立：测量 OK、有效、保存失败、禁止放行。
                Assert.Equal("OK", vm.OverallDisplay);
                Assert.Equal("OK", vm.MeasurementJudgementText);
                Assert.Equal(TestValidity.Valid, vm.TestValidityStatus);
                Assert.Equal("有效", vm.TestValidityText);
                Assert.Equal(ResultSaveState.Failed, vm.ResultPersistenceStatus);
                Assert.Equal("保存失败", vm.DataSaveStatusText);
                Assert.Equal(ReleaseDecision.Forbidden, vm.ProductReleaseDecision);
                Assert.Equal("禁止放行", vm.ProductReleaseText);
                Assert.False(vm.IsProductReleased);
                Assert.False(hw.MockState.GreenLightOn);
                Assert.True(vm.HasRecordSaveError);

                await using (var db = factory.CreateDbContext())
                    Assert.Empty(await db.TestRecords.ToListAsync());

                // 主界面四个维度徽标都在且显示各自文案。
                using var services = new ServiceCollection().BuildServiceProvider();
                var window = new MainWindow(vm, services);
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(1280, 800));
                content.Arrange(new Rect(0, 0, 1280, 800));
                content.UpdateLayout();

                var txtMeasurement = (TextBlock)window.FindName("TxtDimMeasurement");
                var txtValidity = (TextBlock)window.FindName("TxtDimValidity");
                var txtSave = (TextBlock)window.FindName("TxtDimSave");
                var txtRelease = (TextBlock)window.FindName("TxtDimRelease");
                Assert.Equal("OK", txtMeasurement.Text);
                Assert.Equal("有效", txtValidity.Text);
                Assert.Equal("保存失败", txtSave.Text);
                Assert.Equal("禁止放行", txtRelease.Text);
                Assert.Equal(Visibility.Visible, txtRelease.Visibility);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)txtRelease.Parent).Visibility);

                // 数据库恢复 → 手动重试保存 → 自动按统一策略重新评估放行。
                interceptor.FailRecordWrites = false;
                await vm.RetryPendingSaveCommand.ExecuteAsync(null);
                await FlushUiAsync();
                content.UpdateLayout();

                Assert.False(vm.HasRecordSaveError);
                Assert.Equal(ResultSaveState.Saved, vm.ResultPersistenceStatus);
                Assert.Equal("已保存", vm.DataSaveStatusText);
                Assert.Equal(ReleaseDecision.Allowed, vm.ProductReleaseDecision);
                Assert.Equal("允许放行", vm.ProductReleaseText);
                Assert.Equal("允许放行", txtRelease.Text);
                Assert.Equal("已保存", txtSave.Text);
                Assert.True(vm.IsProductReleased);
                Assert.True(hw.MockState.GreenLightOn);

                await using (var db = factory.CreateDbContext())
                    Assert.Single(await db.TestRecords.ToListAsync());
                Assert.Equal(0, pendingStore.Count());
            }
            finally
            {
                if (Directory.Exists(pendingDir))
                    Directory.Delete(pendingDir, recursive: true);
            }
        });

    [Fact]
    public Task MockMode_MeasurementOkButInvalidUnsavedAndForbidden()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
                await db.Database.EnsureCreatedAsync();

            var model = BuildWideVacModel();
            var settings = new AppRuntimeSettings { UseMockHardware = true };
            await using var hw = new HardwareManager();
            await hw.ApplySettingsAsync(settings, 220);

            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

            var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine)
            {
                IsMockMode = true,
                UseBarcode = false
            };
            hw.MockState.CleanerPoweredOn = true;
            var record = await engine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
            await FlushUiAsync();

            Assert.NotNull(record);
            Assert.Equal("OK", vm.OverallDisplay);
            Assert.Equal(ResultSaveState.Mock, vm.ResultPersistenceStatus);
            Assert.Equal(TestValidity.Invalid, vm.TestValidityStatus);
            Assert.Equal("无效", vm.TestValidityText);
            Assert.Equal(ReleaseDecision.Forbidden, vm.ProductReleaseDecision);
            Assert.Equal("禁止放行", vm.ProductReleaseText);
            Assert.Contains("未保存", vm.DataSaveStatusText);
            Assert.False(hw.MockState.GreenLightOn);
        });

    [Fact]
    public Task EngineUsesSingleSharedIProductReleasePolicy_ForManualReviewOutcome()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
                await db.Database.EnsureCreatedAsync();

            var model = BuildWideVacModel();
            var settings = new AppRuntimeSettings { UseMockHardware = false };
            await using var hw = new HardwareManager();
            await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);

            var customPolicy = new FixedDecisionPolicy(ReleaseDecision.ManualReview);
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
            {
                ReleasePolicy = customPolicy
            };
            engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

            var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine)
            {
                IsMockMode = false,
                UseBarcode = false
            };
            Assert.Same(customPolicy, vm.ReleasePolicy);

            hw.MockState.CleanerPoweredOn = true;
            await engine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
            await FlushUiAsync();

            Assert.True(customPolicy.EvaluateCalls > 0);
            Assert.Equal("OK", vm.MeasurementJudgementText);
            Assert.Equal("已保存", vm.DataSaveStatusText);
            Assert.Equal(ReleaseDecision.ManualReview, vm.ProductReleaseDecision);
            Assert.Equal("待人工处理", vm.ProductReleaseText);
            Assert.False(vm.IsProductReleased);
            Assert.False(hw.MockState.GreenLightOn);
        });

    private static VacuumModelSetting BuildWideVacModel()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "RELEASE-VM",
            EnableOpenTest = false,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            VacTime = 1,
            RotateVol = 220,
            OpenHosize = 50,
            PHosize = 19,
            OpenPowerLo = 0, OpenPowerHi = 1e6,
            OpenCurLo = 0, OpenCurHi = 1e3,
            QLo = 0, QHi = 1e5,
            VacuumLo = 0, VacuumHi = 1e3,
            P2Lo = 0, P2Hi = 1e6,
            EfficLo = 0, EfficHi = 1e6
        };
        model.EnsureStepLimits();
        return model;
    }

    private static Task FlushUiAsync()
        => Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle).Task;

    private sealed class FixedDecisionPolicy(ReleaseDecision decision) : IProductReleasePolicy
    {
        public int EvaluateCalls { get; private set; }
        public ReleaseDecision Evaluate(TestOutcome outcome)
        {
            EvaluateCalls++;
            return decision;
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class ToggleRecordFailureInterceptor : SaveChangesInterceptor
    {
        public bool FailRecordWrites { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (FailRecordWrites && eventData.Context!.ChangeTracker.Entries<TestRecord>().Any())
                throw new IOException("Synthetic release-gate storage failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
