#pragma warning disable xUnit1031 // 验收场景需要阻塞 UI 线程/等待后台完成，不能 await（否则会泵消息）
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 测试完成路径的 UI 隔离：主记录落库、保存结果登记、放行判定不依赖 UI 线程；
/// 延迟的完成态展示更新按测试批次隔离，不覆盖新结果、不清空下一台条码，标签打印不漏不重。
/// </summary>
[Collection(WpfCollection.Name)]
public class CompletionUiIsolationTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Completion_WithUiThreadBlocked500ms_PersistsWithoutWaitingForUiUpdates()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(db.Repo, hw, engine)
            {
                IsMockMode = false,
                SerialNumber = "SHIFT-UI",
                UseBarcode = true,
                BarcodeInput = "SN-BLOCK"
            };
            Assert.True(vm.ConfirmBarcodeInput());
            var record = Record("UI-BLOCK-1", "SN-BLOCK", "OK");

            var completion = Task.Run(() => vm.OnTestCompletedAsync(record));
            // 人为阻塞 UI 线程 500 ms：主记录落库与业务登记必须在这段时间内完成，不能等 UI 更新。
            var sw = Stopwatch.StartNew();
            Thread.Sleep(500);
            Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(450));
            Assert.True(
                completion.Wait(TimeSpan.FromSeconds(10)),
                "Test completion waited for the blocked UI thread.");
            await completion;

            using (var ctx = db.Factory.CreateDbContext())
            {
                var saved = ctx.TestRecords.Single(x => x.RecId == record.RecId);
                Assert.Equal("SN-BLOCK", saved.Sn);
            }

            // UI 线程一直未泵消息：展示状态还没变，说明完成路径没有同步 UI 调用。
            Assert.Equal("0", vm.TotalNum);
            Assert.Equal(ResultSaveState.None, vm.ResultPersistenceStatus);

            await FlushUiAsync();

            Assert.Equal("1", vm.TotalNum);
            Assert.Equal("1", vm.OkNum);
            Assert.Equal("0", vm.NgNum);
            Assert.Equal("SN-BLOCK", vm.LastBarcode);
            Assert.Equal(ResultSaveState.Saved, vm.ResultPersistenceStatus);
            Assert.Equal(string.Empty, vm.BarcodeInput);
        });

    [Fact]
    public Task DelayedCompletion_DoesNotClearBarcodeAlreadyScannedForNextProduct()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(db.Repo, hw, engine)
            {
                IsMockMode = false,
                SerialNumber = "SHIFT-UI",
                UseBarcode = true,
                BarcodeInput = "SN-A"
            };
            Assert.True(vm.ConfirmBarcodeInput());

            // UI 线程被阻塞：完成态更新排入队列但不会执行。
            var completion = Task.Run(() => vm.OnTestCompletedAsync(Record("BARCODE-A", "SN-A", "OK")));
            Assert.True(completion.Wait(TimeSpan.FromSeconds(10)));
            await completion;

            // 操作员在 UI 恢复前已扫描下一台条码。
            vm.BarcodeInput = "SN-NEXT";
            Assert.True(vm.ConfirmBarcodeInput());

            await FlushUiAsync();

            // 上一台的延迟更新只更新展示与统计，绝不能清空下一台已扫描的条码。
            Assert.Equal("SN-NEXT", vm.BarcodeInput);
            Assert.True(vm.IsBarcodeConfirmed);
            Assert.Equal("SN-A", vm.LastBarcode);
            Assert.Equal("1", vm.TotalNum);
        });

    [Fact]
    public Task DelayedCompletion_DoesNotOverwriteNewerTestResult()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(db.Repo, hw, engine)
            {
                IsMockMode = false,
                SerialNumber = "SHIFT-UI",
                UseBarcode = false
            };

            // 两台产品的完成态 UI 更新都积压在队列里，B 的批次号高于 A。
            var completionA = Task.Run(() => vm.OnTestCompletedAsync(Record("STALE-A", "SN-OLD", "OK")));
            Assert.True(completionA.Wait(TimeSpan.FromSeconds(10)));
            await completionA;
            var completionB = Task.Run(() => vm.OnTestCompletedAsync(Record("STALE-B", "SN-NEW", "NG")));
            Assert.True(completionB.Wait(TimeSpan.FromSeconds(10)));
            await completionB;

            await FlushUiAsync();

            // 只能看到最新一台 B 的完成态；A 的过期 UI 更新被整段丢弃。
            Assert.Equal("2", vm.TotalNum);
            Assert.Equal("1", vm.OkNum);
            Assert.Equal("1", vm.NgNum);
            Assert.Equal("SN-NEW", vm.LastBarcode);
            Assert.Contains("SN-NEW", vm.LastTestSummaryText);
            Assert.Contains("NG", vm.LastTestSummaryText);
            Assert.Equal(ResultSaveState.Saved, vm.ResultPersistenceStatus);
        });

    [Fact]
    public Task LabelPrinting_IsQueuedOncePerPersistedRecord_EvenWhenOlderUiUpdateIsDropped()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var printer = new CountingLabelPrintService();
            var vm = new MainViewModel(db.Repo, hw, engine, labelPrinter: printer)
            {
                IsMockMode = false,
                SerialNumber = "SHIFT-UI",
                UseBarcode = false
            };
            vm.ActiveModel.AutoPrintLabel = true;
            vm.RuntimeSettings.LabelPrinterName = "TestPrinter";

            // 两条记录完成时 UI 尚未泵消息，第二条会让第一条的 UI 更新过期；
            // 标签打印属于业务动作，必须每台成功落库各入队一次。
            var completionA = Task.Run(() => vm.OnTestCompletedAsync(Record("PRINT-A", "SN-P1", "OK")));
            Assert.True(completionA.Wait(TimeSpan.FromSeconds(10)));
            await completionA;
            var completionB = Task.Run(() => vm.OnTestCompletedAsync(Record("PRINT-B", "SN-P2", "OK")));
            Assert.True(completionB.Wait(TimeSpan.FromSeconds(10)));
            await completionB;

            Assert.Equal(2, printer.Printed.Count);
            Assert.Contains(printer.Printed, x => x.RecId == "PRINT-A");
            Assert.Contains(printer.Printed, x => x.RecId == "PRINT-B");

            await FlushUiAsync();
            Assert.Equal(2, printer.Printed.Count);
            Assert.Equal("SN-P2", vm.LastBarcode);
            Assert.Equal("2", vm.TotalNum);
            Assert.Equal("2", vm.OkNum);
        });

    [Fact]
    public Task ReleaseEvaluation_StillRunsAfterSaveAndLabelQueue_InOrder_WithUiUpdatesDeferred()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);

            var model = new VacuumModelSetting
            {
                ModelName = "UI-RELEASE",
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

            var events = new List<string>();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            engine.UpdateConfiguration(
                model,
                new AppRuntimeSettings { UseMockHardware = false },
                new CalibrationProfile(),
                new CalibrationProfile());
            engine.ReleasePolicy = new RecordingReleasePolicy(events);

            var printer = new CountingLabelPrintService(events);
            var vm = new MainViewModel(db.Repo, hw, engine, labelPrinter: printer)
            {
                IsMockMode = false,
                UseBarcode = false
            };
            vm.ActiveModel.AutoPrintLabel = true;
            vm.RuntimeSettings.LabelPrinterName = "TestPrinter";

            hw.MockState.CleanerPoweredOn = true;
            var record = await Task.Run(() => engine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3),
                CancellationToken.None));
            await FlushUiAsync();

            Assert.NotNull(record);
            Assert.Single(printer.Printed);
            Assert.Equal(DataSaveStatus.Saved, engine.CurrentOutcome.SaveStatus);
            Assert.Equal(ReleaseDecision.Allowed, engine.CurrentReleaseDecision);
            Assert.True(hw.MockState.GreenLightOn);

            // 测试过程中已有基于 Pending 的阶段性评估；最终放行评估必须在「落库登记 + 标签入队」之后。
            int printIndex = events.IndexOf("print");
            int finalReleaseIndex = events.IndexOf("release:Saved");
            Assert.True(printIndex >= 0, "Auto label print was not queued.");
            Assert.True(finalReleaseIndex > printIndex,
                "Final release evaluation ran before label queue: " + string.Join(",", events));
            Assert.Equal(ResultSaveState.Saved, vm.ResultPersistenceStatus);
        });

    [Fact]
    public Task SaveStatusContext_After100kSimulatedTests_KeepsOnlyCurrentTest()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(db.Repo, hw, engine) { IsMockMode = false };

            // 连续模拟 10 万台产品完成：状态槽只保留当前一台，不随历史记录增长。
            for (int i = 0; i < 100_000; i++)
                vm.SetRecordSaveStatus($"SIM-{i:D6}", i % 2 == 0 ? DataSaveStatus.Saved : DataSaveStatus.Failed);

            Assert.Null(vm.GetRecordSaveStatus("SIM-000000"));
            Assert.Null(vm.GetRecordSaveStatus("SIM-099998"));
            Assert.Equal(DataSaveStatus.Failed, vm.GetRecordSaveStatus("SIM-099999"));
            Assert.Equal(DataSaveStatus.Failed,
                engine.GetRecordSaveStatus!(new TestRecord { RecId = "SIM-099999" }));
            Assert.Null(engine.GetRecordSaveStatus!(new TestRecord { RecId = "SIM-000000" }));

            // 确认旧的按 RecId 增长字典已彻底移除。
            Assert.DoesNotContain(
                typeof(MainViewModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
                field => field.FieldType.IsGenericType
                         && field.FieldType.GetGenericTypeDefinition() == typeof(ConcurrentDictionary<,>));

            // 下一台开测时释放上一台上下文。
            vm.OnSnapshotUpdated(new TestSnapshot { Phase = TestPhase.StartingStep });
            Assert.Null(vm.GetRecordSaveStatus("SIM-099999"));
            await FlushUiAsync();
        });

    [Fact]
    public Task SaveStatusContext_ConcurrentReadWrite_NeverReturnsForeignStatusOrThrows()
        => ui.RunAsync(async () =>
        {
            using var db = new TempDb();
            await using var hw = new HardwareManager();
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            var vm = new MainViewModel(db.Repo, hw, engine) { IsMockMode = false };

            var tasks = Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
            {
                for (int i = 0; i < 25_000; i++)
                {
                    string recId = $"W{worker}-{i}";
                    var expected = i % 2 == 0 ? DataSaveStatus.Saved : DataSaveStatus.Failed;
                    vm.SetRecordSaveStatus(recId, expected);
                    var observed = vm.GetRecordSaveStatus(recId);
                    // 并发写入下可能已被其他线程替换成别的记录（返回 null），
                    // 但绝不能返回其它记录的错配状态，也不能抛异常。
                    if (observed is not null)
                        Assert.Equal(expected, observed);
                }
                Assert.Null(vm.GetRecordSaveStatus($"FOREIGN-{worker}"));
            })).ToArray();

            await Task.WhenAll(tasks);
        });

    private static TestRecord Record(string recId, string sn, string result) => new()
    {
        RecId = recId,
        Sn = sn,
        ModelName = "UI-ISO",
        TestQ = 50,
        TestValue = result,
        AddTime = DateTime.Now
    };

    private static Task FlushUiAsync() => System.Windows.Application.Current.Dispatcher
        .InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private sealed class TempDb : IDisposable
    {
        private readonly string _dir;

        public TempDb()
        {
            _dir = Path.Combine(Path.GetTempPath(), $"ots_ui_iso_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_dir);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={Path.Combine(_dir, "ui.db")}")
                .Options;
            Factory = new TestDbFactory(options);
            using (var db = Factory.CreateDbContext())
                db.Database.EnsureCreated();
            Repo = new OnlineTestRepository(Factory);
        }

        public TestDbFactory Factory { get; }
        public OnlineTestRepository Repo { get; }

        public void Dispose()
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
            }
            catch
            {
                // 临时目录清理失败不影响测试结论
            }
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class CountingLabelPrintService(List<string>? events = null) : LabelPrintService
    {
        private readonly object _gate = new();
        public List<TestRecord> Printed { get; } = new();

        public override void PrintInBackground(TestRecord record, LabelOptions options, Action<string>? onError = null)
        {
            lock (_gate)
            {
                Printed.Add(record);
                events?.Add("print");
            }
        }
    }

    private sealed class RecordingReleasePolicy(List<string> events) : IProductReleasePolicy
    {
        public ReleaseDecision Evaluate(TestOutcome outcome)
        {
            lock (events)
                events.Add($"release:{outcome.SaveStatus}");
            return outcome.SaveStatus == DataSaveStatus.Saved
                ? ReleaseDecision.Allowed
                : ReleaseDecision.Forbidden;
        }
    }
}
