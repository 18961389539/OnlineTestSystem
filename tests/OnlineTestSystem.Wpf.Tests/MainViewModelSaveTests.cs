using System.IO;
using System.Globalization;
using System.ComponentModel;
using System.Data.Common;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class MainViewModelSaveTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task MainWindow_UnshownPreviewDoesNotSaveSerialNumber()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.ShiftStatistics.Add(new ShiftStatistics { SerialNumber = "stored", UseSn = false });
                await db.SaveChangesAsync();
            }

            await using var hw = new HardwareManager();
            var vm = new MainViewModel(new OnlineTestRepository(factory), hw,
                new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource))
            {
                SerialNumber = "preview",
                UseBarcode = true
            };
            using var services = new ServiceCollection().BuildServiceProvider();
            var window = new MainWindow(vm, services);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(1200, 800));
            content.Arrange(new Rect(0, 0, 1200, 800));
            content.UpdateLayout();
            Assert.False(window.IsLoaded);
            int contextCountBeforeClose = factory.CreatedCount;
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(contextCountBeforeClose, factory.CreatedCount);

            await using (var db = factory.CreateDbContext())
            {
                var stats = await db.ShiftStatistics.SingleAsync();
                Assert.Equal("stored", stats.SerialNumber);
                Assert.False(stats.UseSn);
            }
        });

    [Fact]
    public Task MainWindow_ShownWindowSavesSerialNumberOnClose()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            using var services = new ServiceCollection()
                .AddDbContextFactory<AppDbContext>(options => options.UseSqlite(connection))
                .AddSingleton<OnlineTestRepository>()
                .BuildServiceProvider();
            var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.ShiftStatistics.Add(new ShiftStatistics
                {
                    SerialNumber = "stored", UseSn = false, TotalNum = 5, OkNum = 4, NgNum = 1, OkPercent = 80
                });
                await db.SaveChangesAsync();
            }

            await using var hw = new HardwareManager();
            var vm = new MainViewModel(services.GetRequiredService<OnlineTestRepository>(), hw,
                new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource))
            {
                SerialNumber = "updated",
                UseBarcode = true
            };
            var window = new MainWindow(vm, services)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                WindowState = WindowState.Normal,
                Left = -32000,
                Top = -32000,
                ShowInTaskbar = false,
                ShowActivated = false,
                Opacity = 0
            };
            ((TextBox)window.FindName("TxtSn")).Focusable = false;
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Loaded += (_, _) => loaded.TrySetResult();
            window.Closed += (_, _) => closed.TrySetResult();
            try
            {
                window.Show();
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));

                await using var db = await factory.CreateDbContextAsync();
                var stats = await db.ShiftStatistics.SingleAsync();
                Assert.Equal("updated", stats.SerialNumber);
                // 条码开关已随配方（VacuumModelSetting.UseBarcode），主界面保存不再回写 UseSn
                Assert.Equal(5, stats.TotalNum);
                Assert.Equal(4, stats.OkNum);
                Assert.Equal(1, stats.NgNum);
            }
            finally
            {
                if (!closed.Task.IsCompleted)
                {
                    window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
        });

    [Fact]
    public Task Lifetime_PrepareForExitStopsMonitorOutputsAndMaintenance()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var factory = new TestDbFactory(options);
            await using (var db = factory.CreateDbContext())
            {
                await DatabaseInitializer.InitializeAsync(db);
                var settings = await db.RuntimeSettings.SingleAsync();
                settings.UseMockHardware = true;
                await db.SaveChangesAsync();
            }

            var repo = new OnlineTestRepository(factory);
            await using var hardware = new HardwareManager();
            var engine = new TestEngine(hardware.IO, hardware.Pressure, hardware.Electric, hardware.TempHumi, hardware.PowerSupply, hardware.AcPowerSource);
            var vm = new MainViewModel(repo, hardware, engine);
            var backup = new DatabaseBackupService(factory);
            var maintenance = new DatabaseMaintenanceService(backup, repo);
            var lifetime = new ApplicationLifetimeService(vm, maintenance);

            await vm.InitializeAsync();
            vm.SerialNumber = "42";
            hardware.MockState.OpenCylinderOn = true;
            engine.StartMonitor();

            await lifetime.PrepareForExitAsync();

            Assert.True(lifetime.IsPrepared);
            Assert.False(engine.IsTesting);
            Assert.False(hardware.IO.IsConnected);
            Assert.False(hardware.MockState.OpenCylinderOn);
            await using (var db = factory.CreateDbContext())
                Assert.Equal("42", (await db.ShiftStatistics.SingleAsync()).SerialNumber);
        });

    [Fact]
    public Task CalibrationViewModel_RejectsNonPositiveFactors()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
                await DatabaseInitializer.InitializeAsync(db);

            var repo = new OnlineTestRepository(factory);
            var vm = new CalibrationViewModel(repo);
            await vm.LoadAsync(220);

            double originalKp2 = vm.KP2;
            vm.KP2 = 0;
            await vm.ConfirmCommand.ExecuteAsync(null);

            Assert.Contains("0", vm.StatusMessage);
            var (amend3a, _) = await repo.GetCalibrationProfilesAsync();
            Assert.Equal(originalKp2, amend3a.KP2);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SaveFailure_RemainsVisibleAfterPollingAndAnotherSuccessfulTest(bool failOnlyRecordWrite)
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var failure = new SaveFailureInterceptor { FailOnlyRecordWrite = failOnlyRecordWrite };
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).AddInterceptors(failure).Options;
            var factory = new TestDbFactory(options);
            await using (var db = factory.CreateDbContext())
                await db.Database.EnsureCreatedAsync();

            var repo = new OnlineTestRepository(factory);
            await using var hw = new HardwareManager();
            var engine = await CreateEngineAsync(hw);
            var vm = new MainViewModel(repo, hw, engine) { IsMockMode = false, BarcodeInput = "FAILED-SN" };
            Assert.True(vm.ConfirmBarcodeInput());
            engine.IsUseBarcodeEnabled = () => true;
            failure.FailWrites = true;

            var record = await RunTestAsync(hw, engine);
            await FlushUiAsync();

            Assert.NotNull(record);
            Assert.Equal("OK", vm.OverallDisplay);
            Assert.True(vm.HasRecordSaveError);
            Assert.Contains(record.RecId, vm.RecordSaveError);
            Assert.Contains("FAILED-SN", vm.RecordSaveError);
            Assert.Contains("OK", vm.RecordSaveError);
            Assert.Contains("保存失败", vm.RecordSaveError);
            string error = vm.RecordSaveError;
            AssertSaveErrorBanner(vm, error);
            Assert.Equal("0", vm.TotalNum);
            await using (var db = factory.CreateDbContext())
                Assert.Empty(await db.TestRecords.ToListAsync());

            var polled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int updates = 0;
            // 待机监控每拍发的是轻量实时帧；这里等同几次轮询，确认轮询不会清掉保存失败提示。
            engine.LiveUpdated += _ =>
            {
                if (Interlocked.Increment(ref updates) >= 3)
                    polled.TrySetResult();
            };
            hw.MockState.CleanerPoweredOn = false;
            engine.StartMonitor();
            try
            {
                await polled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                await engine.StopMonitorAsync();
            }
            await FlushUiAsync();

            Assert.Equal(error, vm.RecordSaveError);
            Assert.Equal("OK", vm.OverallDisplay);
            Assert.Equal(engine.CurrentSnapshot.StepMessage, vm.StepMessage);
            AssertSaveErrorBanner(vm, error);

            failure.FailWrites = false;
            vm.BarcodeInput = "SAVED-SN";
            Assert.True(vm.ConfirmBarcodeInput());
            await RunTestAsync(hw, engine);
            await FlushUiAsync();

            Assert.Equal("1", vm.TotalNum);
            Assert.Equal("SAVED-SN", vm.LastBarcode);
            Assert.Equal(error, vm.RecordSaveError);
            Assert.True(vm.HasRecordSaveError);
            AssertSaveErrorBanner(vm, error);
            await using (var db = factory.CreateDbContext())
            {
                var saved = Assert.Single(await db.TestRecords.ToListAsync());
                Assert.Equal("SAVED-SN", saved.Sn);
            }
        });

    [Fact]
    public Task MockCompletion_DoesNotReportSaveFailureOrWriteProductionResults()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
                await db.Database.EnsureCreatedAsync();

            await using var hw = new HardwareManager();
            var engine = await CreateEngineAsync(hw);
            var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine) { IsMockMode = true };
            await RunTestAsync(hw, engine);
            await FlushUiAsync();

            Assert.Equal("OK", vm.OverallDisplay);
            Assert.False(vm.HasRecordSaveError);
            Assert.Equal(string.Empty, vm.RecordSaveError);
            Assert.Equal("0", vm.TotalNum);
            await using (var db = factory.CreateDbContext())
                Assert.Empty(await db.TestRecords.ToListAsync());
        });

    [Fact]
    public Task MainViewModel_CapturesShiftSerialWhenTestStarts()
        => ui.RunAsync(async () =>
        {
                using var connection = new SqliteConnection("Data Source=:memory:");
                await connection.OpenAsync();
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
                await using (var db = factory.CreateDbContext())
                    await db.Database.EnsureCreatedAsync();

                await using var hw = new HardwareManager();
                var engine = await CreateEngineAsync(hw);
                var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine)
                {
                    IsMockMode = false,
                    SerialNumber = "ORIGINAL-SHIFT"
                };
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.SnapshotUpdated += snapshot =>
                {
                    if (snapshot.Phase == TestPhase.StartingStep)
                        started.TrySetResult();
                };

                var run = RunTestAsync(hw, engine);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                vm.SerialNumber = "CHANGED-SHIFT";
                var record = await run;
                await FlushUiAsync();

                Assert.NotNull(record);
                await using var savedDb = factory.CreateDbContext();
                var stats = await savedDb.ShiftStatistics.SingleAsync();
                Assert.Equal("ORIGINAL-SHIFT", stats.SerialNumber);
        });

    [Fact]
    public Task MainWindow_LocksTestIdentityAndHidesUnusedBarcode()
        => ui.RunAsync(async () =>
        {
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
                await using var hw = new HardwareManager();
                var vm = new MainViewModel(new OnlineTestRepository(factory), hw,
                    new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource))
                {
                    UseBarcode = true,
                    BarcodeInput = "SN-001"
                };
                using var services = new ServiceCollection().BuildServiceProvider();
                var window = new MainWindow(vm, services);
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(1200, 800));
                content.Arrange(new Rect(0, 0, 1200, 800));
                content.UpdateLayout();
                var barcode = (TextBox)window.FindName("TxtSn");
                var serial = (TextBox)window.FindName("TxtSerialNumber");
                var barcodeSection = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(barcode));

                Assert.False(barcode.IsReadOnly);
                Assert.False(serial.IsReadOnly);
                Assert.Equal(Visibility.Visible, barcodeSection.Visibility);

                vm.IsTesting = true;
                vm.CurrentPhase = TestPhase.WaitingStabilize;
                content.UpdateLayout();
                await FlushUiAsync();

                Assert.True(barcode.IsReadOnly);
                Assert.True(serial.IsReadOnly);
                Assert.Equal(Loc.T("TxtBarcodeLocked", "Locked for this test"), vm.BarcodeStatusText);

                vm.IsTesting = false;
                vm.CurrentPhase = TestPhase.Idle;
                vm.UseBarcode = false;
                content.UpdateLayout();
                await FlushUiAsync();

                Assert.Equal(Visibility.Collapsed, barcodeSection.Visibility);
                Assert.Contains(
                    Loc.T("ActionTitleStart", "Start the test (F9)"),
                    vm.OperatorActionTitle);
        });

    [Fact]
    public Task HistoryExport_DefaultScopeMatchesVisibleFilteredRows()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "R1", Sn = "SN-A", AddTime = DateTime.Today.AddHours(1) },
                    new TestRecord { RecId = "R2", Sn = "SN-B", AddTime = DateTime.Today.AddHours(2) },
                    new TestRecord { RecId = "R3", Sn = "SN-C", AddTime = DateTime.Today.AddHours(3) });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true,
                FromDate = DateTime.Today,
                ToDate = DateTime.Today
            };
            Assert.NotNull(vm.GetExportUnavailableReason());
            await vm.QueryAsync();
            vm.RecordFilter = "sn-b";
            Assert.Equal(1, vm.VisibleRecordCount);
            Assert.Equal(3, vm.TotalRecordCount);
            Assert.True(vm.ExportVisibleOnly);

            string path = NewHistoryExportPath();
            string emptyPath = NewHistoryExportPath();
            string allPath = NewHistoryExportPath();
            string sortedPath = NewHistoryExportPath();
            try
            {
                Assert.Equal(path, await vm.ExportToExcelAsync(path));
                AssertHistoryExportIds(path, ["R2"]);

                vm.RecordFilter = "not-found";
                Assert.Equal(0, vm.VisibleRecordCount);
                Assert.Null(await vm.ExportToExcelAsync(emptyPath));
                Assert.False(File.Exists(emptyPath));
                Assert.True(vm.HasStatusError);

                vm.ExportAllMatching = true;
                Assert.Null(vm.GetExportUnavailableReason());
                Assert.Equal(allPath, await vm.ExportToExcelAsync(allPath));
                AssertHistoryExportIds(allPath, ["R3", "R2", "R1"]);
                Assert.False(vm.HasStatusError);

                vm.RecordFilter = "SN-";
                Assert.False(vm.ExportAllMatching);
                vm.RecordView.SortDescriptions.Add(new SortDescription(nameof(TestRecord.RecId), ListSortDirection.Ascending));
                Assert.Equal(sortedPath, await vm.ExportToExcelAsync(sortedPath));
                AssertHistoryExportIds(sortedPath, ["R1", "R2", "R3"]);

                vm.ExportAllMatching = true;
                await vm.QueryAsync();
                Assert.True(vm.ExportVisibleOnly);

                vm.FromDate = DateTime.Today.AddDays(-1);
                vm.ToDate = DateTime.Today.AddDays(-1);
                await vm.QueryAsync();
                Assert.True(vm.HasQueried);
                Assert.Equal(0, vm.TotalRecordCount);
                Assert.Null(await vm.ExportToExcelAsync(emptyPath));
                Assert.Contains("上次查询没有记录", vm.StatusText);
            }
            finally
            {
                foreach (var file in new[] { path, emptyPath, allPath, sortedPath })
                    if (File.Exists(file)) File.Delete(file);
            }
        });

    [Fact]
    public Task HistoryExport_PagedQueryCanExplicitlyExportAllMatchingRecords()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var interceptor = new HistoryQueryInterceptor();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).AddInterceptors(interceptor).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.AddRange(Enumerable.Range(0, 1003).Select(i => new TestRecord
                {
                    RecId = $"R{i:D4}", Sn = $"SN{i:D4}", AddTime = DateTime.Today.AddMilliseconds(i)
                }));
                db.TestRecords.Add(new TestRecord { RecId = "OUTSIDE", Sn = "SN0000", AddTime = DateTime.Today.AddDays(-1) });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true, FromDate = DateTime.Today, ToDate = DateTime.Today
            };
            await vm.QueryAsync();
            Assert.Equal(1003, vm.TotalRecordCount);
            Assert.Equal(HistoryQueryViewModel.DefaultPageSize, vm.Records.Count);
            vm.RecordFilter = "SN1002";
            Assert.Equal(1, vm.VisibleRecordCount);

            string visiblePath = NewHistoryExportPath();
            string allPath = NewHistoryExportPath();
            string removedPath = NewHistoryExportPath();
            try
            {
                Assert.Equal(visiblePath, await vm.ExportToExcelAsync(visiblePath));
                AssertHistoryExportIds(visiblePath, ["R1002"]);

                // 修改条件或查询失败都不应改变上次成功查询的范围。
                vm.FromDate = DateTime.Today.AddDays(-1);
                vm.QueryFieldIndex = 2;
                vm.Keyword = "SN0000";
                interceptor.FailReads = true;
                await Assert.ThrowsAsync<IOException>(() => vm.QueryAsync());
                interceptor.FailReads = false;
                vm.ExportAllMatching = true;
                Assert.Equal(allPath, await vm.ExportToExcelAsync(allPath));
                AssertHistoryExportIds(allPath, Enumerable.Range(0, 1003).Reverse().Select(i => $"R{i:D4}").ToArray());

                await using (var db = factory.CreateDbContext())
                    await db.TestRecords.ExecuteDeleteAsync();
                Assert.Null(await vm.ExportToExcelAsync(removedPath));
                Assert.False(File.Exists(removedPath));
                Assert.True(vm.HasStatusError);
                Assert.Contains("查询结果已变化", vm.StatusText);
            }
            finally
            {
                foreach (var file in new[] { visiblePath, allPath, removedPath })
                    if (File.Exists(file)) File.Delete(file);
            }
        });

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public Task HistoryExport_ScopeControlsShowCountsAndResetWhenFilterChanges(string language)
        => ui.RunAsync(() =>
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var originalLanguage = dictionaries[1];
            dictionaries[1] = new ResourceDictionary
            {
                Source = new Uri($"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml", UriKind.Relative)
            };
            try
            {
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
                var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
                {
                    HasQueried = true,
                    TotalRecordCount = 3
                };
                vm.Records.Add(new HistoryRecordRow { RecId = "R1", Sn = "SN-A" });
                vm.Records.Add(new HistoryRecordRow { RecId = "R2", Sn = "SN-B" });
                vm.Records.Add(new HistoryRecordRow { RecId = "R3", Sn = "SN-C" });
                vm.RecordFilter = "SN-B";

                using var services = new ServiceCollection().BuildServiceProvider();
                var window = new HistoryQueryWindow(vm, services);
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(900, 560));
                content.Arrange(new Rect(0, 0, 900, 560));
                content.UpdateLayout();
                var radios = Descendants<RadioButton>(content).ToArray();
                var visible = Assert.Single(radios.Where(r =>
                    BindingOperations.GetBinding(r, RadioButton.IsCheckedProperty)?.Path.Path == "ExportVisibleOnly"));
                var all = Assert.Single(radios.Where(r =>
                    BindingOperations.GetBinding(r, RadioButton.IsCheckedProperty)?.Path.Path == "ExportAllMatching"));
                Assert.True(visible.IsChecked);
                Assert.False(all.IsChecked);
                Assert.Contains("1", Assert.IsType<string>(visible.Content));
                Assert.Contains("3", Assert.IsType<string>(all.Content));
                Assert.Contains(language == "zh-CN" ? "忽略表内筛选" : "ignores table filter", (string)all.Content);
                var bounds = all.TransformToAncestor(content).TransformBounds(new Rect(all.RenderSize));
                Assert.True(bounds.Left >= 0 && bounds.Right <= content.ActualWidth);
                Assert.True(bounds.Top >= 0 && bounds.Bottom <= content.ActualHeight);

                var provider = Assert.IsAssignableFrom<ISelectionItemProvider>(
                    new RadioButtonAutomationPeer(all).GetPattern(PatternInterface.SelectionItem));
                provider.Select();
                Assert.True(vm.ExportAllMatching);
                Assert.False(visible.IsChecked);
                Assert.True(all.IsChecked);

                vm.RecordFilter = "SN-C";
                Assert.False(vm.ExportAllMatching);
                Assert.True(visible.IsChecked);
                Assert.False(all.IsChecked);
            }
            finally
            {
                dictionaries[1] = originalLanguage;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task HistoryExport_IsDisabledWhileAnotherQueryIsRunning()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var interceptor = new HistoryQueryInterceptor();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).AddInterceptors(interceptor).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.Add(new TestRecord { RecId = "R1", Sn = "SN-A", AddTime = DateTime.Today });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true, FromDate = DateTime.Today, ToDate = DateTime.Today
            };
            using var services = new ServiceCollection().BuildServiceProvider();
            var window = new HistoryQueryWindow(vm, services);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(900, 560));
            content.Arrange(new Rect(0, 0, 900, 560));
            content.UpdateLayout();
            var export = Assert.Single(Descendants<Button>(content).Where(b => Equals(b.Content, "导出 Excel")));
            var filter = Assert.Single(Descendants<TextBox>(content).Where(t =>
                BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path.Path == "RecordFilter"));
            var scopes = Descendants<RadioButton>(content).ToArray();
            Assert.Equal(2, scopes.Length);

            interceptor.PauseReads = true;
            var query = vm.QueryCommand.ExecuteAsync(null);
            try
            {
                await interceptor.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await FlushUiAsync();
                Assert.False(export.IsEnabled);
                Assert.False(filter.IsEnabled);
                Assert.All(scopes, r => Assert.False(r.IsEnabled));
            }
            finally
            {
                interceptor.Resume.TrySetResult();
                await query;
            }
            await FlushUiAsync();
            Assert.True(export.IsEnabled);
            Assert.True(filter.IsEnabled);
            Assert.All(scopes, r => Assert.True(r.IsEnabled));
        });

    [Theory]
    [InlineData("zh-CN", 1060, 550)]
    [InlineData("en-US", 1060, 550)]
    [InlineData("zh-CN", 980, 550)]
    [InlineData("en-US", 980, 550)]
    [InlineData("zh-CN", 1217, 661)]
    [InlineData("en-US", 1217, 661)]
    public Task ModelSettings_ToolbarButtonsRemainVisibleAndSeparate(string language, double width, double height)
        => ui.RunAsync(async () =>
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var originalLanguage = dictionaries[1];
            dictionaries[1] = new ResourceDictionary
            {
                Source = new Uri($"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml", UriKind.Relative)
            };
            try
            {
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
                var repo = new OnlineTestRepository(factory);
                var settings = new ModelSettingsViewModel(repo);
                settings.QTime = 1;
                settings.SelectedModelRow = new VacuumModelSetting { ModelName = "TEST" };
                settings.ActiveModelName = "OTHER";
                var page = new ModelSettingsPageView { DataContext = settings };
                page.SetResourceReference(Control.FontFamilyProperty, "FontFamily.Ui");
                page.UseLayoutRounding = true;
                page.SnapsToDevicePixels = true;
                var content = (FrameworkElement)page;

                // 删除已收进「···」菜单，顶栏只保留高频动作 + 更多。
                string[] keys =
                [
                    "BtnQuery", "BtnCopyRecipe", "BtnDiscardRecipe", "BtnSaveRecipe",
                    "BtnSelect", "BtnMoreActions"
                ];
                foreach (bool canEdit in new[] { false, true })
                {
                    settings.CanEditModels = canEdit;
                    content.Measure(new Size(width, height));
                    content.Arrange(new Rect(0, 0, width, height));
                    content.UpdateLayout();
                    var labels = keys.Select(key => (string)Application.Current.FindResource(key)).ToArray();
                    var buttons = labels.Select(label => Assert.Single(Descendants<Button>(content).Where(b =>
                        Equals(b.Content, label) || Descendants<TextBlock>(b).Any(t => t.Text == label)))).ToArray();

                    if (!canEdit)
                    {
                        foreach (int hiddenIndex in new[] { 1, 2, 3 })
                            Assert.Equal(Visibility.Collapsed, buttons[hiddenIndex].Visibility);
                    }

                    int[] activeIndices = canEdit ? [0, 1, 2, 3, 4, 5] : [0, 4, 5];
                    var bounds = buttons.Select(b => b.TransformToAncestor(content).TransformBounds(new Rect(b.RenderSize))).ToArray();

                    foreach (int i in activeIndices)
                    {
                        Assert.Equal(Visibility.Visible, buttons[i].Visibility);
                        Assert.True(buttons[i].Focusable && buttons[i].IsTabStop);
                        foreach (int j in activeIndices)
                        {
                            if (j <= i) continue;
                            var overlap = Rect.Intersect(bounds[i], bounds[j]);
                            Assert.True(overlap.IsEmpty || overlap.Width <= 0.1 || overlap.Height <= 0.1,
                                $"{keys[i]} and {keys[j]} overlap by {overlap.Width:F1} DIP");
                        }
                        Assert.True(bounds[i].Left >= -0.1 && bounds[i].Right <= content.ActualWidth + 0.1 &&
                                    bounds[i].Top >= -0.1 && bounds[i].Bottom <= content.ActualHeight + 0.1,
                            $"{keys[i]} is outside the visible content area");
                        var caption = Assert.Single(Descendants<TextBlock>(buttons[i]).Where(t => t.Text == labels[i]));
                        var captionBounds = caption.TransformToAncestor(buttons[i]).TransformBounds(new Rect(caption.RenderSize));
                        double roundingTolerance = 0.5 / VisualTreeHelper.GetDpi(caption).DpiScaleX + 0.05;
                        Assert.True(caption.ActualWidth + roundingTolerance >= TextWidth(caption) &&
                                    captionBounds.Left >= -0.1 && captionBounds.Right <= buttons[i].ActualWidth + 0.1,
                            $"{keys[i]} label is clipped: width {caption.ActualWidth:F2}/{TextWidth(caption):F2}, " +
                            $"bounds {captionBounds.Left:F2}–{captionBounds.Right:F2} of {buttons[i].ActualWidth:F2}, canEdit {canEdit}");
                    }
                }
            }
            finally
            {
                dictionaries[1] = originalLanguage;
            }
        });

    [Fact]
    public Task ModelSettings_FilteringAndSelectingDoNotMarkSettingsDirty()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.VacuumSettings.AddRange(
                    new VacuumModelSetting { ModelName = "Alpha", LineNum = 1 },
                    new VacuumModelSetting { ModelName = "Beta", LineNum = 2 });
                await db.SaveChangesAsync();
            }

            var repo = new OnlineTestRepository(factory);
            var settings = new ModelSettingsViewModel(repo);
            await settings.LoadAsync();
            Assert.False(settings.IsDirty);
            var page = new ModelSettingsPageView { DataContext = settings };
            var content = (FrameworkElement)page;
            content.Measure(new Size(1060, 550));
            content.Arrange(new Rect(0, 0, 1060, 550));
            content.UpdateLayout();
            var filter = Assert.Single(Descendants<TextBox>(content).Where(t =>
                BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path.Path == "ModelFilter"));
            var list = Assert.Single(Descendants<ListBox>(content).Where(g =>
                BindingOperations.GetBinding(g, ItemsControl.ItemsSourceProperty)?.Path.Path == "ModelView"));

            list.SelectedItem = settings.Models[0];
            Assert.Same(settings.Models[0], settings.SelectedModelRow);
            Assert.False(settings.IsDirty);
            filter.Text = "beta";
            await FlushUiAsync();
            Assert.Equal("Beta", Assert.Single(settings.ModelView.Cast<VacuumModelSetting>()).ModelName);
            Assert.False(settings.IsDirty);
            filter.Text = "no match";
            await FlushUiAsync();
            Assert.Empty(settings.ModelView.Cast<VacuumModelSetting>());
            Assert.False(settings.IsDirty);
            filter.Text = string.Empty;
            await FlushUiAsync();
            Assert.Equal(2, settings.ModelView.Cast<VacuumModelSetting>().Count());
            Assert.False(settings.IsDirty);

            await using (var db = factory.CreateDbContext())
            {
                Assert.Empty(await db.RuntimeSettings.ToListAsync());
                Assert.Empty(await db.ShiftStatistics.ToListAsync());
                Assert.Equal(new[] { "Alpha", "Beta" },
                    await db.VacuumSettings.OrderBy(m => m.Id).Select(m => m.ModelName).ToArrayAsync());
            }

            settings.QTime++;
            Assert.True(settings.IsDirty);
            settings.ModelFilter = "Alpha";
            await FlushUiAsync();
            Assert.True(settings.IsDirty);
        });

    [Theory]
    [InlineData("zh-CN", 1070, "L/s")]
    [InlineData("en-US", 1070, "m3/min")]
    [InlineData("zh-CN", 1904, "m3/min")]
    [InlineData("en-US", 1904, "L/s")]
    public Task Measurements_DoNotOverlapOrClipOnNarrowAndWideScreens(string language, double width, string flowUnit)
        => ui.RunAsync(async () =>
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var originalLanguage = dictionaries[1];
            dictionaries[1] = new ResourceDictionary
            {
                Source = new Uri($"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml", UriKind.Relative)
            };
            try
            {
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
                await using var hw = new HardwareManager();
                var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
                var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine)
                {
                    FlowUnitText = flowUnit,
                    OpenFlow = MeasuredField.FromValue(23.45, JudgementStatus.Ok),
                    OpenPower = MeasuredField.FromValue(690, JudgementStatus.Ng),
                    OpenCurrent = MeasuredField.FromValue(3.45, JudgementStatus.Ok),
                    InletPower = MeasuredField.FromValue(615, JudgementStatus.Ok),
                    InletEfficiency = MeasuredField.FromValue(45.67, JudgementStatus.Ok),
                    MaxVacuum = MeasuredField.Empty
                };
                using var services = new ServiceCollection().BuildServiceProvider();
                var window = new MainWindow(vm, services);
                var content = (FrameworkElement)window.Content;
                var scroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                for (int i = 0; i < 3; i++)
                {
                    content.Measure(new Size(width, 554));
                    content.Arrange(new Rect(0, 0, width, 554));
                    content.UpdateLayout();
                    await FlushUiAsync();
                }

                var rows = Descendants<MeasurementRow>(content).ToArray();
                Assert.Equal(6, rows.Length);
                foreach (var row in rows)
                {
                    var value = Assert.Single(Descendants<TextBlock>(row)
                        .Where(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "Value.DisplayValue"));
                    var cell = (FrameworkElement)VisualTreeHelper.GetParent(value);
                    var texts = Descendants<TextBlock>(cell).ToArray();
                    Assert.Equal(3, texts.Length);
                    var symbol = texts[0];
                    var unit = texts[2];
                    Assert.True(value.ActualWidth >= TextWidth(value) - 0.1, $"{row.Label}: value is clipped");
                    Assert.True(unit.ActualWidth >= TextWidth(unit) - 0.1, $"{row.Label}: unit is clipped");
                    var symbolBounds = symbol.TransformToAncestor(cell).TransformBounds(new Rect(symbol.RenderSize));
                    var valueBounds = value.TransformToAncestor(cell).TransformBounds(new Rect(value.RenderSize));
                    var unitBounds = unit.TransformToAncestor(cell).TransformBounds(new Rect(unit.RenderSize));
                    Assert.True(symbolBounds.Right <= valueBounds.Left + 0.1, $"{row.Label}: symbol overlaps value");
                    Assert.True(valueBounds.Right <= unitBounds.Left + 0.1, $"{row.Label}: value overlaps unit");
                    Assert.True(unitBounds.Right <= cell.ActualWidth + 0.1, $"{row.Label}: unit exceeds cell");
                    var visibleUnit = unit.TransformToAncestor(scroll).TransformBounds(new Rect(unit.RenderSize));
                    Assert.True(visibleUnit.Left >= 0 && visibleUnit.Right <= scroll.ActualWidth,
                        $"{row.Label}: unit is outside the initial viewport");
                }

                var flowText = Assert.Single(Descendants<TextBlock>(rows[0])
                    .Where(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "Value.DisplayValue"));
                Assert.Equal("23.45", flowText.Text);
                var flowCell = (FrameworkElement)VisualTreeHelper.GetParent(flowText);
                Assert.Equal(flowUnit, Descendants<TextBlock>(flowCell).Last().Text);
            }
            finally
            {
                dictionaries[1] = originalLanguage;
            }
        });

    [Fact]
    public Task LongMeasurement_ExpandsScrollableContentWithoutClipping()
        => ui.RunAsync(async () =>
        {
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
            await using var hw = new HardwareManager();
            var vm = new MainViewModel(new OnlineTestRepository(factory), hw,
                new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource))
            {
                FlowUnitText = "m3/min",
                OpenFlow = MeasuredField.FromValue(23.45, JudgementStatus.Ok)
            };
            using var services = new ServiceCollection().BuildServiceProvider();
            var window = new MainWindow(vm, services);
            var content = (FrameworkElement)window.Content;
            var scroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
            // 长数值不再撑开整页，而是在测量区内部滚动；页面本身保持无横向滚动。
            var measurementScroll = (ScrollViewer)window.FindName("MeasurementScrollViewer");
            // 页面本身有 1040px 的 MinWidth；本测试关注“长数值是否撑开单元格”，
            // 先移除页面级最小宽度，避免它掩盖内容宽度的增长。
            ((FrameworkElement)scroll.Content).MinWidth = 0;
            for (int i = 0; i < 3; i++)
            {
                content.Measure(new Size(650, 554));
                content.Arrange(new Rect(0, 0, 650, 554));
                content.UpdateLayout();
                await FlushUiAsync();
            }
            var flowRow = Descendants<MeasurementRow>(content).First();
            var value = Assert.Single(Descendants<TextBlock>(flowRow)
                .Where(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "Value.DisplayValue"));
            var cell = (FrameworkElement)VisualTreeHelper.GetParent(value);
            double initialCellWidth = cell.ActualWidth;
            vm.OpenFlow = MeasuredField.FromValue(1234567890123456, JudgementStatus.Ng);
            for (int i = 0; i < 3; i++)
            {
                content.UpdateLayout();
                await FlushUiAsync();
            }

            var unit = Descendants<TextBlock>(cell).Last();
            var valueBounds = value.TransformToAncestor(cell).TransformBounds(new Rect(value.RenderSize));
            var unitBounds = unit.TransformToAncestor(cell).TransformBounds(new Rect(unit.RenderSize));
            Assert.True(value.ActualWidth >= TextWidth(value) - 0.1);
            Assert.True(valueBounds.Right <= unitBounds.Left + 0.1);
            Assert.True(unitBounds.Right <= cell.ActualWidth + 0.1);
            Assert.True(measurementScroll.ExtentWidth > measurementScroll.ViewportWidth);
            Assert.True(cell.ActualWidth > initialCellWidth,
                $"Expected the measurement cell to grow for a long value: before={initialCellWidth}, after={cell.ActualWidth}.");
            var beforeScroll = cell.TransformToAncestor(measurementScroll).TransformBounds(new Rect(cell.RenderSize));
            measurementScroll.ScrollToHorizontalOffset(Math.Max(0, beforeScroll.Left));
            content.UpdateLayout();
            await FlushUiAsync();
            var cellInScroll = cell.TransformToAncestor(measurementScroll).TransformBounds(new Rect(cell.RenderSize));
            Assert.True(cellInScroll.Left >= -0.1);
            Assert.True(cellInScroll.Right <= measurementScroll.ActualWidth + 0.1,
                $"cell right={cellInScroll.Right}, viewport={measurementScroll.ActualWidth}, " +
                $"extent={measurementScroll.ExtentWidth}, cellWidth={cell.ActualWidth}");
        });

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public Task ElectricFrequency_MainAndDebugViewsDisplaySameMockReadingInHertz(string language)
        => ui.RunAsync(async () =>
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var originalLanguage = dictionaries[1];
            dictionaries[1] = new ResourceDictionary
            {
                Source = new Uri($"/OnlineTestSystem.Wpf;component/Resources/Strings.{language}.xaml", UriKind.Relative)
            };
            try
            {
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
                var repo = new OnlineTestRepository(factory);
                await using var hw = new HardwareManager();
                var engine = await CreateEngineAsync(hw);
                var main = new MainViewModel(repo, hw, engine);
                var debug = new DeviceDebugViewModel(hw, repo);
                var readingReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.SnapshotUpdated += snapshot =>
                {
                    if (snapshot.IsLiveElectricAvailable == true)
                        readingReady.TrySetResult();
                };
                engine.StartMonitor();
                try
                {
                    await readingReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await FlushUiAsync();
                    await debug.ReadElectricCommand.ExecuteAsync(null);

                    using var services = new ServiceCollection().BuildServiceProvider();
                    var mainWindow = new MainWindow(main, services);
                    var debugWindow = new DeviceDebugWindow(debug);
                    foreach (var window in new Window[] { mainWindow, debugWindow })
                    {
                        var content = (FrameworkElement)window.Content;
                        content.Measure(new Size(1200, 800));
                        content.Arrange(new Rect(0, 0, 1200, 800));
                        content.UpdateLayout();
                    }

                    var mainValue = Assert.Single(Descendants<TextBlock>((FrameworkElement)mainWindow.Content)
                        .Where(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "RtFrequency"));
                    var debugContent = (FrameworkElement)debugWindow.Content;
                    var debugValue = Assert.Single(Descendants<TextBox>(debugContent)
                        .Where(t => BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path.Path == "Frequency"));
                    Assert.Equal("50", mainValue.Text);
                    Assert.Equal(mainValue.Text, debugValue.Text);
                    Assert.Contains(Descendants<TextBlock>(VisualTreeHelper.GetParent(mainValue)), t => t.Text == "Hz");
                    Assert.Contains(Descendants<TextBlock>(VisualTreeHelper.GetParent(debugValue)), t => t.Text == "Hz");
                    Assert.DoesNotContain(Descendants<TextBlock>(debugContent), t => t.Text == "PF");
                }
                finally
                {
                    await engine.StopMonitorAsync();
                }
            }
            finally
            {
                dictionaries[1] = originalLanguage;
            }
        });

    [Fact]
    public Task MeasurementRow_BulletGaugePositionAndNearLimitBehavior()
        => ui.RunAsync(() =>
        {
            var row = new MeasurementRow { Lower = "10", Upper = "110" };
            Assert.Equal(-1, row.MarkerFraction);
            Assert.False(row.IsNearLimit);

            row.Value = MeasuredField.FromValue(60, JudgementStatus.Ok);
            Assert.Equal(0.50, row.MarkerFraction, 3);
            Assert.False(row.IsNearLimit);

            row.Value = MeasuredField.FromValue(105, JudgementStatus.Ok);
            Assert.InRange(row.MarkerFraction, 0.72, 0.80);
            Assert.True(row.IsNearLimit);

            row.Value = MeasuredField.FromValue(5, JudgementStatus.Ng);
            Assert.InRange(row.MarkerFraction, 0.03, 0.199);

            row.Value = MeasuredField.FromValue(150, JudgementStatus.Ng);
            Assert.InRange(row.MarkerFraction, 0.801, 0.97);
            return Task.CompletedTask;
        });

    [Fact]
    public Task RangeInputBox_FlagsInvalidAndInvertedRanges()
        => ui.RunAsync(() =>
        {
            var box = new RangeInputBox { LowerText = "10", UpperText = "5" };
            Assert.True(box.HasRangeError);
            Assert.False(string.IsNullOrWhiteSpace(box.RangeErrorText));

            box.UpperText = "20";
            Assert.False(box.HasRangeError);

            box.LowerText = "abc";
            Assert.True(box.HasRangeError);

            box.LowerText = "1";
            Assert.False(box.HasRangeError);
            return Task.CompletedTask;
        });

    [Fact]
    public Task MainViewModel_WorkflowStepsFollowConfiguredStepOrder()
        => ui.RunAsync(async () =>
        {
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
            await using var hw = new HardwareManager();
            var vm = new MainViewModel(new OnlineTestRepository(factory), hw,
                new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource));

            vm.ActiveModel.EnableOpenTest = true;
            vm.ActiveModel.EnableVacTest = true;
            vm.ActiveModel.EnableEta1Test = false;
            vm.ActiveModel.EnableEta2Test = false;
            vm.ActiveModel.EnableEta3Test = false;
            vm.ActiveModel.StepOrder = $"{TestSteps.Vac},{TestSteps.Open}";

            vm.RefreshWorkflowSteps(0, TestPhase.Idle, JudgementStatus.NotTested);

            // 引擎会按「全堵 → 全开」跑，主页面也必须这么显示，否则进度会指错步骤
            Assert.Equal(2, vm.WorkflowSteps.Count);
            Assert.Equal(Loc.T("ChkFullClosedVac", "Full Closed Test"), vm.WorkflowSteps[0].Title);
            Assert.Equal(Loc.T("ChkFullOpenTest", "Full Open Test"), vm.WorkflowSteps[1].Title);
            Assert.Equal(
                $"{vm.WorkflowSteps[0].Title}  →  {vm.WorkflowSteps[1].Title}",
                vm.WorkflowSummaryText);
        });

    [Fact]
    public Task MainViewModel_ThemeStepperAndNavigationLockWorkCorrectly()
        => ui.RunAsync(async () =>
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var originalTheme = dictionaries[0];
            try
            {
                var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
                await using var hw = new HardwareManager();
                var vm = new MainViewModel(new OnlineTestRepository(factory), hw,
                    new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource));

                // 流程摘要取自配方（ActiveModel），不再是全局运行设置
                vm.ActiveModel.EnableOpenTest = true;
                vm.ActiveModel.EnableEta1Test = true;
                vm.ActiveModel.EnableVacTest = true;
                vm.IsTesting = true;
                Assert.False(vm.CanSwitchPage);
                Assert.False(vm.CanResetStats);

                vm.RefreshWorkflowSteps(2, TestPhase.WaitingStabilize, JudgementStatus.NotTested);
                Assert.Equal(3, vm.WorkflowSteps.Count);
                Assert.Equal("Done", vm.WorkflowSteps[0].State);
                Assert.Equal("Active", vm.WorkflowSteps[1].State);
                Assert.Equal("Pending", vm.WorkflowSteps[2].State);

                bool initialDark = vm.IsDarkTheme;
                vm.ToggleThemeCommand.Execute(null);
                Assert.Equal(!initialDark, vm.IsDarkTheme);
                Assert.Contains("Theme.Dark.xaml", dictionaries[0].Source!.OriginalString, StringComparison.OrdinalIgnoreCase);

                vm.ToggleThemeCommand.Execute(null);
                Assert.Equal(initialDark, vm.IsDarkTheme);
                Assert.Contains("Theme.xaml", dictionaries[0].Source!.OriginalString, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                dictionaries[0] = originalTheme;
                App.ApplyTheme(false, persist: false);
            }
        });

    [Fact]
    public Task HistoryQueryViewModel_NgOnlyFilterUpdatesCounts()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "R1", Sn = "SN1", TestValue = "OK", AddTime = DateTime.Today.AddHours(1) },
                    new TestRecord { RecId = "R2", Sn = "SN2", TestValue = "NG", AddTime = DateTime.Today.AddHours(2) },
                    new TestRecord { RecId = "R3", Sn = "SN3", TestValue = "OK", AddTime = DateTime.Today.AddHours(3) });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true,
                FromDate = DateTime.Today,
                ToDate = DateTime.Today.AddDays(1)
            };
            await vm.QueryCommand.ExecuteAsync(null);
            Assert.Equal(3, vm.VisibleRecordCount);
            Assert.Equal(2, vm.VisibleOkCount);
            Assert.Equal(1, vm.VisibleNgCount);

            vm.FilterNgOnly = true;
            Assert.Equal(1, vm.VisibleRecordCount);
            Assert.Equal(0, vm.VisibleOkCount);
            Assert.Equal(1, vm.VisibleNgCount);
        });

    [Fact]
    public Task Initialize_RejectedRecipe_KeepsUiOpenAndBlocksProductionUntilFixed()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await DatabaseInitializer.InitializeAsync(db);
                var settings = await db.RuntimeSettings.SingleAsync();
                settings.UseMockHardware = true;
                // 把激活配方的功率下限改到上限之上，校验器必然拒绝。
                var model = await db.VacuumSettings.SingleAsync(m => m.ModelName == settings.ActiveModelName);
                model.OpenPowerLo = model.OpenPowerHi + 10;
                await db.SaveChangesAsync();
            }

            var repo = new OnlineTestRepository(factory);
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(repo, hw, engine);

            // 配方不合规不再让程序退出：界面照开，只把生产挡住。
            await vm.InitializeAsync();

            Assert.True(vm.IsConfigurationBlocked);
            Assert.NotNull(vm.ConfigurationError);
            Assert.Equal("CfgErrInvalidField", vm.ConfigurationError!.Code);
            Assert.True(vm.HasHardwareWarning);
            Assert.Equal(
                Loc.T("MsgConfigBlockedSummary", "Production is paused: the active recipe does not pass configuration checks."),
                vm.HardwareWarning);
            Assert.Contains("取值无效", vm.HardwareWarningDetail);
            Assert.DoesNotContain("invalid range", vm.HardwareWarningDetail);
            // 被拒时不该去连硬件、也不该起监控。
            Assert.False(hw.IO.IsConnected);

            // 配方还没修好，手动「继续监控」也不能把生产接回去。
            await vm.ResumeMonitoringAsync();
            Assert.True(vm.IsConfigurationBlocked);
            Assert.False(hw.IO.IsConnected);

            await using (var db = factory.CreateDbContext())
            {
                var activeName = (await db.RuntimeSettings.SingleAsync()).ActiveModelName;
                var model = await db.VacuumSettings.SingleAsync(m => m.ModelName == activeName);
                model.OpenPowerLo = 0;
                await db.SaveChangesAsync();
            }

            // 修好保存后重载：阻断解除，监控自动恢复，告警条让回硬件状态。
            Assert.True(await vm.TryReloadConfigurationAsync());
            Assert.False(vm.IsConfigurationBlocked);
            Assert.Null(vm.ConfigurationError);
            Assert.False(vm.HasHardwareWarning);
            Assert.True(hw.IO.IsConnected);
            await engine.StopMonitorAsync();
        });

    [Fact]
    public Task ConfigErrorText_LocalizesCodedExceptionsAndFallsBackSafely()
        => ui.RunAsync(() =>
        {
            // 带码：换成中文文案并填占位参数。
            Assert.Equal(
                "机型「C3003-B3」的参数 OpenPowerHi 取值无效（必须大于 0，且下限不得高于上限）。",
                ConfigErrorText.Describe(new TestConfigurationException(
                    "CfgErrInvalidField", "Model 'C3003-B3' has an invalid range for OpenPowerHi.",
                    "C3003-B3", "OpenPowerHi")));

            // 带码但资源缺键：退回英文原文，不显示空串。
            Assert.Equal("Raw technical text.",
                ConfigErrorText.Describe(new TestConfigurationException("CfgErrNotRegistered", "Raw technical text.")));

            // 本地化文案需要参数而抛出点漏传：退回英文原文，不把 "{0}" 显示给操作员。
            Assert.Equal("Model '' refers to missing calibration profile ''.",
                ConfigErrorText.Describe(new TestConfigurationException(
                    "CfgErrModelCalibrationKey", "Model '' refers to missing calibration profile ''.")));

            // 无码的旧抛出点：直接用英文描述。
            Assert.Equal("Plain old message.",
                ConfigErrorText.Describe(new TestConfigurationException("Plain old message.")));

            // 硬件安全异常同构。
            Assert.Equal("控制器未确认全部输出已关闭，请保持测试台断电并联系维护。",
                ConfigErrorText.Describe(new HardwareSafetyException(
                    "HwErrOutputsUnsafe", "The controller did not confirm that all outputs are OFF.")));

            // 无关异常原样透出，不做任何猜测。
            Assert.Equal("boom", ConfigErrorText.Describe(new IOException("boom")));
            return Task.CompletedTask;
        });

    [Fact]
    public Task RoleBasedNavigation_HidesUnauthorizedPagesAndRedirectsOnDowngrade()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var session = new SessionService();
            using var services = new ServiceCollection()
                .AddDbContextFactory<AppDbContext>(b => b.UseSqlite(connection))
                .AddSingleton<OnlineTestRepository>()
                .AddSingleton(session)
                .BuildServiceProvider();
            var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.InitializeAsync(db);
            }

            await using var hw = new HardwareManager();
            var engine = await CreateEngineAsync(hw);
            var vm = new MainViewModel(services.GetRequiredService<OnlineTestRepository>(), hw, engine, session: session);

            session.SignIn(new AppUser { Id = 1, UserName = "op", DisplayName = "Operator", Role = UserRole.Operator });
            Assert.True(vm.CanAccessTestBenchPage);
            Assert.True(vm.CanAccessHistoryPage);
            Assert.True(vm.CanAccessModelSettingsPage);
            Assert.True(vm.CanAccessQualityPage);
            Assert.False(vm.CanAccessCalibrationDebugPage);
            Assert.False(vm.CanAccessSystemSettingsPage);
            Assert.False(vm.CanAccessDeviceOpsPage);
            Assert.False(vm.CanAccessUsersAuditPage);
            Assert.False(vm.ShowResetStatsButton);

            var window = new MainWindow(vm, services);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(1280, 800));
            content.Arrange(new Rect(0, 0, 1280, 800));
            content.UpdateLayout();

            Assert.Equal(Visibility.Visible, ((Button)window.FindName("NavHistoryButton")).Visibility);
            Assert.Equal(Visibility.Visible, ((Button)window.FindName("NavModelSettingsButton")).Visibility);
            Assert.Equal(Visibility.Visible, ((Button)window.FindName("NavQualityButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("NavCalibrationDebugButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("NavSystemSettingsButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("NavDeviceOpsButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("NavUsersAuditButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("BtnGoDebug")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("BtnResetStats")).Visibility);

            session.SignIn(new AppUser { Id = 2, UserName = "ins", DisplayName = "Inspector", Role = UserRole.Inspector });
            await FlushUiAsync();
            Assert.True(vm.CanAccessCalibrationDebugPage);
            Assert.True(vm.CanAccessDeviceOpsPage);
            Assert.True(vm.CanAccessUsersAuditPage);
            Assert.True(vm.ShowResetStatsButton);
            Assert.False(vm.CanAccessSystemSettingsPage);
            Assert.Equal(Visibility.Visible, ((Button)window.FindName("NavCalibrationDebugButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("NavSystemSettingsButton")).Visibility);

            session.SignIn(new AppUser { Id = 3, UserName = "admin", DisplayName = "Admin", Role = UserRole.Administrator });
            await FlushUiAsync();
            Assert.True(vm.CanAccessSystemSettingsPage);
            Assert.Equal(Visibility.Visible, ((Button)window.FindName("NavSystemSettingsButton")).Visibility);

            // 空闲锁定时仍保留当前角色可见的导航页签
            session.Lock();
            await FlushUiAsync();
            Assert.True(vm.CanAccessSystemSettingsPage);

            // 从管理员降级为操作员时，若正处于系统设置页，应自动退回在线测试页
            session.SignIn(new AppUser { Id = 3, UserName = "admin", DisplayName = "Admin", Role = UserRole.Administrator });
            vm.CurrentPage = WorkbenchPage.SystemSettings;
            session.SignIn(new AppUser { Id = 1, UserName = "op", DisplayName = "Operator", Role = UserRole.Operator });
            await FlushUiAsync();
            await WaitUntilAsync(
                () => vm.CurrentPage == WorkbenchPage.TestBench,
                "降级为操作员后应自动退回在线测试页");

            window.Close();
        });

    [Fact]
    public Task QuickSwitchModel_LoadsSavedRecipesAndActivatesSelected()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await DatabaseInitializer.InitializeAsync(db);
                var rt = await db.RuntimeSettings.SingleAsync();
                rt.UseMockHardware = true;
                await db.SaveChangesAsync();
            }

            var repo = new OnlineTestRepository(factory);
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(repo, hw, engine);
            await vm.InitializeAsync();

            try
            {
                await vm.LoadQuickSwitchModelsAsync();
                Assert.True(vm.QuickSwitchModels.Count >= 2);
                var target = vm.QuickSwitchModels.First(m =>
                    !string.Equals(m.ModelName, vm.ActiveModel.ModelName, StringComparison.OrdinalIgnoreCase));

                // 测试进行中不允许切换
                vm.IsTesting = true;
                Assert.False(await vm.QuickActivateModelAsync(target));

                vm.IsTesting = false;
                Assert.True(await vm.QuickActivateModelAsync(target));
                Assert.Equal(target.ModelName, vm.ActiveModel.ModelName);
                Assert.Equal(target.ModelName, vm.ModelNameText);
            }
            finally
            {
                await engine.StopMonitorAsync();
            }
        });

    [Fact]
    public Task HelpWindow_SelectsExtraDocsAndButtonsDoNotOverlap()
        => ui.RunAsync(() =>
        {
            var help = new HelpWindow(HelpWindow.TroubleshootingPageIndex, UserRole.Operator);
            var content = (FrameworkElement)help.Content;
            content.Measure(new Size(1220, 800));
            content.Arrange(new Rect(0, 0, 1220, 800));
            content.UpdateLayout();

            help.SelectPage(HelpWindow.TroubleshootingPageIndex);
            help.SelectPage(HelpWindow.GetRoleDocPageIndex(UserRole.Inspector));

            var roleCardBtn = Descendants<Button>(content).Single(b =>
                Equals(b.Content, Application.Current.FindResource("HelpExportRoleCard")));
            var exportBtn = Descendants<Button>(content).Single(b =>
                Equals(b.Content, Application.Current.FindResource("HelpExportPdf")));
            var closeBtn = Descendants<Button>(content).Single(b =>
                Equals(b.Content, Application.Current.FindResource("BtnClose")));

            var r1 = roleCardBtn.TransformToAncestor(content).TransformBounds(new Rect(roleCardBtn.RenderSize));
            var r2 = exportBtn.TransformToAncestor(content).TransformBounds(new Rect(exportBtn.RenderSize));
            var r3 = closeBtn.TransformToAncestor(content).TransformBounds(new Rect(closeBtn.RenderSize));

            Assert.True(Rect.Intersect(r1, r2).IsEmpty);
            Assert.True(Rect.Intersect(r2, r3).IsEmpty);
            help.Close();
            return Task.CompletedTask;
        });

    private static string NewHistoryExportPath()
        => Path.Combine(Path.GetTempPath(), $"ots-{Guid.NewGuid().ToString("N")[..12]}.xlsx");

    private static void AssertHistoryExportIds(string path, IReadOnlyList<string> expected)
    {
        using var book = new XLWorkbook(path);
        Assert.Equal(2, book.Worksheets.Count);
        foreach (var sheet in book.Worksheets)
        {
            var actual = Enumerable.Range(3, expected.Count).Select(row => sheet.Cell(row, 1).GetString());
            Assert.Equal(expected, actual);
            Assert.True(sheet.Cell(expected.Count + 3, 1).IsEmpty());
        }
    }

    private static double TextWidth(TextBlock text) => new FormattedText(
        text.Text, CultureInfo.CurrentCulture, text.FlowDirection,
        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
        text.FontSize, text.Foreground, VisualTreeHelper.GetDpi(text).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private static async Task<TestEngine> CreateEngineAsync(HardwareManager hw)
    {
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        // 测试项组合随配方走：Engine 读 model，不再读 settings
        var model = new VacuumModelSetting
        {
            VacTime = 1, VacuumLo = 0, VacuumHi = 100,
            EnableOpenTest = false, EnableEta1Test = false, EnableVacTest = true
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        return engine;
    }

    private static Task<TestRecord?> RunTestAsync(HardwareManager hw, TestEngine engine)
    {
        hw.MockState.CleanerPoweredOn = true;
        return engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3), CancellationToken.None);
    }

    private static Task FlushUiAsync() => Application.Current.Dispatcher
        .InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    /// <summary>
    /// 轮询到界面状态收敛为止。固定 Task.Delay(50) 在高负载 CI 上要么不够（偶发失败），
    /// 要么白等；只要条件可判定，就应该按条件等待。
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition, string because, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));
        while (DateTime.UtcNow < deadline)
        {
            await FlushUiAsync();
            if (condition()) return;
            await Task.Delay(10);
        }

        Assert.True(condition(), $"Timed out waiting for: {because}");
    }

    private static void AssertSaveErrorBanner(MainViewModel vm, string error)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(vm, services);
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(1200, 800));
        content.Arrange(new Rect(0, 0, 1200, 800));
        content.UpdateLayout();
        var text = Assert.Single(Descendants<TextBlock>(content).Where(t => t.Text == error));
        var banner = Assert.IsType<Border>(VisualTreeHelper.GetParent(text));
        Assert.Equal(Visibility.Visible, banner.Visibility);
        Assert.True(banner.ActualHeight > 0);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public int CreatedCount { get; private set; }

        public AppDbContext CreateDbContext()
        {
            CreatedCount++;
            return new(options);
        }
    }

    private sealed class SaveFailureInterceptor : SaveChangesInterceptor
    {
        public bool FailWrites { get; set; }
        public bool FailOnlyRecordWrite { get; init; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (FailWrites && (!FailOnlyRecordWrite || eventData.Context!.ChangeTracker.Entries<TestRecord>().Any()))
                throw new IOException("Synthetic storage failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public Task HistoryRefresh_RequeriesWithLastConditions()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "R1", Sn = "SN-A", ModelName = "M", AddTime = DateTime.Today.AddHours(1) },
                    new TestRecord { RecId = "R2", Sn = "SN-B", ModelName = "M", AddTime = DateTime.Today.AddHours(2) });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true, FromDate = DateTime.Today, ToDate = DateTime.Today
            };
            await vm.QueryAsync();
            Assert.Equal(2, vm.TotalRecordCount);
            Assert.True(vm.CanRefresh);

            // 用户改动界面上的条件，但刷新应沿用上次成功查询的条件。
            vm.Keyword = "changed-but-not-queried";
            vm.QueryFieldIndex = 2;

            // 数据库新增一条记录后刷新，应拉到新数据。
            await using (var db = factory.CreateDbContext())
            {
                db.TestRecords.Add(new TestRecord { RecId = "R3", Sn = "SN-C", ModelName = "M", AddTime = DateTime.Today.AddHours(3) });
                await db.SaveChangesAsync();
            }
            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.Equal(3, vm.TotalRecordCount);
            Assert.Equal(3, vm.Records.Count);
            Assert.Contains(vm.Records, r => r.RecId == "R3");
        });

    [Fact]
    public Task HistoryClearCommands_ResetBothKeywords()
        => ui.RunAsync(() =>
        {
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                Keyword = "db-keyword",
                RecordFilter = "table-filter"
            };
            Assert.Equal("db-keyword", vm.Keyword);
            Assert.Equal("table-filter", vm.RecordFilter);

            vm.ClearKeywordCommand.Execute(null);
            vm.ClearRecordFilterCommand.Execute(null);

            Assert.Equal(string.Empty, vm.Keyword);
            Assert.Equal(string.Empty, vm.RecordFilter);
            return Task.CompletedTask;
        });

    [Fact]
    public Task Export_ReportsCancelledAndReenablesButton()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.Add(new TestRecord { RecId = "R1", Sn = "SN-A", AddTime = DateTime.Today });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true, FromDate = DateTime.Today, ToDate = DateTime.Today
            };
            await vm.QueryAsync();
            Assert.True(vm.CanExportNow);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            string path = NewHistoryExportPath();
            string? result = await vm.ExportToExcelAsync(path, cts.Token);

            Assert.Null(result);
            Assert.True(vm.HasStatusError);
            Assert.Contains("取消", vm.StatusText);
            Assert.True(vm.CanExportNow);
            Assert.False(vm.IsExporting);
            if (File.Exists(path)) File.Delete(path);
        });

    [Fact]
    public Task HistoryDetail_ShowsTruncationHintForLongSameSnChain()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                var rows = Enumerable.Range(0, 52).Select(i => new TestRecord
                {
                    RecId = $"R{i:D3}", Sn = "SN-SAME", ModelName = "M",
                    AddTime = DateTime.Today.AddMinutes(i), TestValue = "OK"
                });
                db.TestRecords.AddRange(rows);
                await db.SaveChangesAsync();
            }

            var detail = new HistoryDetailViewModel(new OnlineTestRepository(factory));
            var current = new TestRecord { RecId = "R051", Sn = "SN-SAME", ModelName = "M", AddTime = DateTime.Today.AddMinutes(51), TestValue = "OK" };
            await detail.LoadAsync(current);

            Assert.False(detail.IsBusy);
            Assert.False(detail.HasError);
            Assert.Equal(50, detail.SameSnRecords.Count);
            Assert.True(detail.HasSameSnHint);
            Assert.Contains("50", detail.SameSnHint);
        });

    [Fact]
    public Task QuickRanges_ClearTableFilterAndUseExpectedDates()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "Y1", Sn = "SN-Y", AddTime = DateTime.Today.AddDays(-1).AddHours(10) },
                    new TestRecord { RecId = "T1", Sn = "SN-T", AddTime = DateTime.Today.AddHours(10) });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter());
            // 默认值应与“近 7 天”快捷范围一致（今天在内共 7 天）。
            Assert.Equal(DateTime.Today.AddDays(-6), vm.FromDate);

            vm.RecordFilter = "leftover-filter";
            await vm.QuickYesterdayCommand.ExecuteAsync(null);

            // 快捷范围清空表内筛选，只保留昨天记录。
            Assert.Equal(string.Empty, vm.RecordFilter);
            Assert.True(vm.UseTimeRange);
            Assert.Equal(DateTime.Today.AddDays(-1), vm.FromDate);
            Assert.Equal(vm.FromDate, vm.ToDate);
            Assert.Equal(1, vm.TotalRecordCount);
            Assert.Contains(vm.Records, r => r.RecId == "Y1");

            // “近 7 天”同样清空表内筛选，并覆盖今天与昨天。
            vm.RecordFilter = "again";
            await vm.QuickLast7DaysCommand.ExecuteAsync(null);
            Assert.Equal(string.Empty, vm.RecordFilter);
            Assert.Equal(DateTime.Today.AddDays(-6), vm.FromDate);
            Assert.Equal(2, vm.TotalRecordCount);
        });

    [Fact]
    public Task MainViewModel_BarcodeConfirmClear_WaitingPowerOff_AndRetryPendingSave()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await using (var db = factory.CreateDbContext())
                await DatabaseInitializer.InitializeAsync(db);

            string pendingDir = Path.Combine(Path.GetTempPath(), $"ots_pending_retry_{Guid.NewGuid():N}");
            Directory.CreateDirectory(pendingDir);
            try
            {
                var repo = new OnlineTestRepository(factory);
                var pendingStore = new PendingTestRecordStore(pendingDir);
                await using var hw = new HardwareManager();
                var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
                var vm = new MainViewModel(repo, hw, engine, pendingStore: pendingStore)
                {
                    UseBarcode = true
                };

                vm.BarcodeInput = "  SN-1001  ";
                Assert.True(vm.ConfirmBarcodeInput());
                Assert.Equal("SN-1001", vm.BarcodeInput);
                Assert.True(vm.IsBarcodeConfirmed);

                // 再次修改条码应解除已确认状态
                vm.BarcodeInput = "SN-1002";
                Assert.False(vm.IsBarcodeConfirmed);

                vm.ClearBarcodeCommand.Execute(null);
                Assert.Equal(string.Empty, vm.BarcodeInput);
                Assert.False(vm.IsBarcodeConfirmed);

                // 等待断电状态应在完成态提示残余电流
                vm.CurrentPhase = TestPhase.Completed;
                vm.ResultPersistenceStatus = ResultSaveState.Saved;
                vm.RtCurrent = "2.35";
                vm.IsWaitingPowerOff = true;
                Assert.Contains("2.35", vm.OperatorActionDetail);
                Assert.Contains("2.35", vm.OperatorActionProgressText);

                // 无历史记录时上次测试快捷操作不可用
                Assert.False(vm.CanPrintLastLabel);
                Assert.False(vm.CanViewLastDetail);

                // 待存记录手动重试补存
                await pendingStore.EnqueueAsync(new TestRecord
                {
                    RecId = "R-RETRY-1",
                    Sn = "SN-RETRY",
                    ModelName = "C3003-B3",
                    TestValue = "OK",
                    AddTime = DateTime.Now
                });
                vm.RecordSaveError = "Pending";
                vm.ResultPersistenceStatus = ResultSaveState.Failed;
                await vm.RetryPendingSaveCommand.ExecuteAsync(null);
                Assert.False(vm.HasRecordSaveError);
                Assert.Equal(ResultSaveState.Saved, vm.ResultPersistenceStatus);
                Assert.Single(await repo.QueryRecordsAsync(HistoryQueryType.ByRecId, "R-RETRY-1", null, null));

                // 重载后上次记录快捷操作可用，测试中自动禁用
                await vm.ReloadConfigurationAsync();
                vm.CurrentPhase = TestPhase.Completed;
                Assert.NotNull(vm.LastTestRecord);
                Assert.True(vm.CanPrintLastLabel);
                Assert.True(vm.CanViewLastDetail);

                vm.IsTesting = true;
                Assert.False(vm.CanPrintLastLabel);
                Assert.False(vm.CanViewLastDetail);
            }
            finally
            {
                if (Directory.Exists(pendingDir))
                    Directory.Delete(pendingDir, recursive: true);
            }
        });

    [Fact]
    public Task BarcodeInputWindow_HasCancelButtonAndInlineEmptyError()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            var dlg = new BarcodeInputWindow();
            var content = (FrameworkElement)dlg.Content;
            content.Measure(new Size(450, 290));
            content.Arrange(new Rect(0, 0, 450, 290));
            content.UpdateLayout();

            var cancelBtn = (Button)dlg.FindName("BtnCancel");
            var confirmBtn = (Button)dlg.FindName("BtnConfirm");
            var errorTxt = (TextBlock)dlg.FindName("TxtError");
            Assert.True(cancelBtn.IsCancel);
            Assert.True(confirmBtn.IsDefault);
            Assert.Equal(Visibility.Collapsed, errorTxt.Visibility);

            confirmBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible, errorTxt.Visibility);
        });

    private sealed class HistoryQueryInterceptor : DbCommandInterceptor
    {
        public bool FailReads { get; set; }
        public bool PauseReads { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (FailReads) throw new IOException("Synthetic query failure");
            if (PauseReads)
            {
                Started.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}

public sealed class WpfDispatcherFixture : IDisposable
{
    private readonly TaskCompletionSource<Dispatcher> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;

    public WpfDispatcherFixture()
    {
        _thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/OnlineTestSystem.Wpf;component/Resources/Theme.xaml", UriKind.Relative)
                });
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/OnlineTestSystem.Wpf;component/Resources/Strings.zh-CN.xaml", UriKind.Relative)
                });
                app.Resources.Add("BoolToVisibilityConverter", new BoolToVisibilityConverter());
                app.Resources.Add("InverseBoolConverter", new InverseBoolConverter());
                app.Resources.Add("JudgementBrushConverter", new JudgementBrushConverter());
                app.Resources.Add("JudgementBackgroundConverter", new JudgementBackgroundConverter());
                app.Resources.Add("JudgementSymbolConverter", new JudgementSymbolConverter());
                app.Resources.Add("PassRateBrushConverter", new PassRateBrushConverter());
                app.Resources.Add("ChannelStateTextConverter", new ChannelStateTextConverter());
                app.Resources.Add("ChannelStateBrushConverter", new ChannelStateBrushConverter());
                app.Resources.Add("DeviceNameConverter", new DeviceNameConverter());
                app.Resources.Add("DeviceEventKindConverter", new DeviceEventKindConverter());
                app.Resources.Add("DeviceEventMessageConverter", new DeviceEventMessageConverter());
                _ready.SetResult(app.Dispatcher);
                app.Run();
            }
            catch (Exception ex)
            {
                if (!_ready.TrySetException(ex)) throw;
            }
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public async Task RunAsync(Func<Task> test)
    {
        var dispatcher = await _ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await (await dispatcher.InvokeAsync(test)).WaitAsync(TimeSpan.FromSeconds(30));
    }

    public void Dispose()
    {
        if (_ready.Task.IsCompletedSuccessfully)
            _ready.Task.Result.Invoke(() => Application.Current.Shutdown());
        if (!_thread.Join(TimeSpan.FromSeconds(5)))
            throw new TimeoutException("WPF dispatcher did not shut down.");
    }
}
