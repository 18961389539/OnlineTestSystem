using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class HistoryDetailViewModelTests : IDisposable
{
    private const string ModelName = "DETAIL-MODEL";

    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;
    private readonly string _snapshot;

    public HistoryDetailViewModelTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_detail_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "detail.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using (var db = _factory.CreateDbContext())
        {
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

            var model = new VacuumModelSetting
            {
                ModelName = ModelName,
                LineNum = 1,
                QLo = 40,
                QHi = 60,
                OpenPowerLo = 0,
                OpenPowerHi = 800,
                OpenCurLo = 0,
                OpenCurHi = 10,
                P2Lo = 0,
                P2Hi = 900,
                EfficLo = 0,
                EfficHi = 90,
                VacuumLo = 0,
                VacuumHi = 50
            };
            db.VacuumSettings.Add(model);
            db.SaveChanges();

            // 启用步骤随配方走：直接写在机型上，快照从 model 读取
            model.EnableOpenTest = true;
            model.EnableVacTest = true;
            db.SaveChanges();
            _snapshot = SpecSnapshot.From(
                model,
                new CalibrationProfile { ProfileKey = "Amend3a" },
                new EnvironmentReading(21.0, 50, 101.0, "Sensor", EnvironmentDataQuality.Measured)).ToJson();
        }

        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public Task Load_BuildsMeasurementsMarginAndSameSnHistory()
        => _ui.RunAsync(async () =>
        {
            var t = new DateTime(2026, 12, 4, 9, 0, 0);

            var ok = Record("R1", "SN-1", t, ok: true, q: 50);
            var ng = Record("R2", "SN-1", t.AddMinutes(1), ok: false, q: 130);

            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.AddRange(ok, ng);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryDetailViewModel(_repo);
            await vm.LoadAsync(ng);

            Assert.True(vm.HasDetail);
            Assert.True(vm.IsNg);
            Assert.False(vm.IsOk);
            Assert.Equal("SN-1", vm.SnText);
            Assert.Equal("R2", vm.RecIdText);
            Assert.Equal(Loc.T("HdLimitSnapshot", "Record snapshot"), vm.LimitSourceText);
            Assert.Equal("Amend3a", vm.CalibrationText);

            var flow = Assert.Single(vm.Measurements, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);
            Assert.False(string.IsNullOrWhiteSpace(flow.ItemLabel));
            Assert.Equal("NG", flow.StatusText);
            Assert.True(flow.IsNg);
            Assert.True(flow.IsLowMargin);
            Assert.Equal("-350.0%", flow.MarginText);
            Assert.Equal("40 ~ 60 L/s", flow.RangeText);

            // 报告构建器生成的全开/全闭派生项必须有本地化显示名，历史详情不能直接露出 OpenVacuum / VacPower 等内部键。
            string[] derivedKeys = ["OpenVacuum", "OpenP2", "OpenEta", "VacPower", "VacCurrent", "VacQ", "VacP2", "VacEta"];
            var derived = vm.Measurements.Where(x => derivedKeys.Contains(x.ItemKey)).ToList();
            Assert.NotEmpty(derived);
            Assert.All(derived, item =>
            {
                Assert.False(string.IsNullOrWhiteSpace(item.ItemLabel));
                Assert.NotEqual(item.ItemKey, item.ItemLabel);
            });

            Assert.True(vm.HasEnvironment);
            Assert.Contains("21.0", vm.TemperatureText);

            Assert.True(vm.HasSameSnRecords);
            Assert.Equal(2, vm.SameSnRecords.Count);
            Assert.True(vm.SameSnRecords[0].IsCurrent);
            Assert.Equal("NG", vm.SameSnRecords[0].Result);
            Assert.Equal("OK", vm.SameSnRecords[1].Result);
            Assert.Equal("130 L/s", vm.SameSnRecords[0].QText);
            Assert.Equal("—", vm.SameSnRecords[0].P2Text);
            Assert.Equal("—", vm.SameSnRecords[0].EtaText);
            Assert.Equal("10", vm.SameSnRecords[0].VacuumText);
        });

    [Fact]
    public Task Load_MarksCurrentLimitsAndUntraceableSn()
        => _ui.RunAsync(async () =>
        {
            var t = new DateTime(2026, 12, 4, 10, 0, 0);
            var record = Record("R1", "R1", t, ok: true, q: 50, snapshot: string.Empty);

            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.Add(record);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryDetailViewModel(_repo);
            await vm.LoadAsync(record);

            Assert.True(vm.HasDetail);
            Assert.Equal(Loc.T("HdNotRecorded", "Not recorded"), vm.LimitSourceText);
            Assert.Equal(Loc.T("HdNotRecorded", "Not recorded"), vm.CalibrationText);
            Assert.Equal(Loc.T("HdNotRecorded", "Not recorded"), vm.StepsText);
            Assert.False(vm.HasSameSnRecords);
            Assert.True(vm.HasSameSnHint);
            Assert.False(string.IsNullOrWhiteSpace(vm.SameSnHint));
            Assert.Empty(vm.Measurements);
        });

    [Fact]
    public Task Load_MarksDefaultEnvironmentAndUnknownResult()
        => _ui.RunAsync(async () =>
        {
            var t = new DateTime(2026, 12, 4, 11, 0, 0);
            string defaultEnvSnapshot = SpecSnapshot.From(
                new VacuumModelSetting { ModelName = "M1" },
                new CalibrationProfile { ProfileKey = "Amend3a" },
                new EnvironmentReading(20.0, 60, 101.3, "Default", EnvironmentDataQuality.Default)).ToJson();
            var record = Record(
                "R3", "R3", t, ok: true, q: 50, snapshot: defaultEnvSnapshot,
                result: "ABORT", temp: 20.0, humidity: 60, pressure: 101.3);

            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.Add(record);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryDetailViewModel(_repo);
            await vm.LoadAsync(record);

            Assert.True(vm.HasDetail);
            Assert.False(vm.IsOk);
            Assert.False(vm.IsNg);
            Assert.True(vm.HasEnvironment);
            Assert.True(vm.IsEnvironmentDefault);
            Assert.Equal("20.0 °C", vm.TemperatureText);
            Assert.Equal("60.0 %RH", vm.HumidityText);
            Assert.Equal("101.3 kPa", vm.PressureText);
        });

    [Fact]
    public Task Load_ShowsRawAndProcessedValuesWithAlgorithmParameters()
        => _ui.RunAsync(async () =>
        {
            var t = new DateTime(2026, 12, 30, 10, 0, 0);
            var options = DataQualityOptions.Default with
            {
                FormalMethod = DataQualityMethod.MadFilteredMean,
                MadThreshold = 4.5
            };
            var quality = new DataQualityReport
            {
                FormalMethod = options.FormalMethod,
                Options = options,
                IsValidJudgement = true,
                Alarms =
                {
                    new DataQualityAlarm("SensorFrozen", "Power", TestSteps.Open, "Formal",
                        DataQualityCodes.SeverityCritical, "Sensor frozen: Power repeated 4 samples.", "maxIdenticalRun=4")
                }
            };
            var runData = new TestRunData
            {
                Run = new TestRun
                {
                    RecId = "DQ-R1",
                    Sn = "SN-DQ",
                    ModelName = ModelName,
                    LineNum = 1,
                    TestValue = "OK",
                    Standard = "CN",
                    StartedAt = t,
                    EndedAt = t.AddSeconds(3),
                    DurationMs = 3000,
                    StepCount = 1,
                    SampleCount = 1
                },
                Steps = new List<TestStepRecord>
                {
                    new()
                    {
                        Step = TestSteps.Open, StepOrder = 1, StartedAt = t, EndedAt = t.AddSeconds(2),
                        DurationMs = 2000, StabilityMode = StabilityModes.Fixed, SampleCount = 1
                    }
                },
                Samples = new List<TestSample>
                {
                    new()
                    {
                        Step = TestSteps.Open, Stage = "Formal", Sequence = 2, ElapsedMs = 1500,
                        VoltageV = 220, ProcessedVoltageV = 220,
                        PowerW = 9999, ProcessedPowerW = 690,
                        VacuumKpa = 10, ProcessedVacuumKpa = 10,
                        Quality = "Rejected", QualityReason = "Spike;MadOutlier(z=40)",
                        Discarded = true, DiscardReason = "Spike",
                        DataQualityFlags = "Spike, MadOutlier", SampledAt = t
                    }
                },
                Calculation = new TestCalculationSnapshot
                {
                    DataQualityJson = DataQualityReportJson.Serialize(quality)
                }
            };
            await _repo.SaveTestRunAsync(runData);

            var record = Record("DQ-R1", "SN-DQ", t, ok: true, q: 50);
            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.Add(record);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryDetailViewModel(_repo);
            await vm.LoadAsync(record);

            Assert.True(vm.HasDataQuality);
            Assert.Single(vm.QualitySamples);
            var row = vm.QualitySamples[0];
            Assert.Equal("9999", row.RawPowerW);
            Assert.Equal("690", row.ProcessedPowerW);
            Assert.Contains("Spike", row.Reason);
            Assert.True(row.IsAbnormal);
            Assert.Contains("MadFilteredMean", vm.DataQualitySummaryText);
            Assert.Contains("MAD=4.5", vm.DataQualityParamsText);
            var alarm = Assert.Single(vm.QualityAlarms);
            Assert.Equal("SensorFrozen", alarm.Code);
            Assert.Contains("SensorFrozen", alarm.DisplayText);
        });

    [Fact]
    public Task Load_LoadsCurveAndComparisonRunInSingleBundle()
        => _ui.RunAsync(async () =>
        {
            var t = new DateTime(2026, 12, 30, 11, 0, 0);
            await _repo.SaveTestRunAsync(SampleRun("CMP-OK", "SN-CMP", "OK", t));
            await _repo.SaveTestRunAsync(SampleRun("CMP-NG", "SN-OTHER", "NG", t.AddMinutes(-5)));

            var record = Record("CMP-OK", "SN-CMP", t, ok: true, q: 50);
            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.Add(record);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryDetailViewModel(_repo);
            await vm.LoadAsync(record);

            Assert.True(vm.HasDetail);
            Assert.True(vm.HasRawCurve);
            Assert.NotEmpty(vm.VoltageCurve);
            Assert.True(vm.HasComparison);
            Assert.NotNull(vm.Comparison);
            Assert.Contains("CMP-NG", vm.ComparisonTargetText);
        });

    private static TestRunData SampleRun(string recId, string sn, string result, DateTime t)
        => new()
        {
            Run = new TestRun
            {
                RecId = recId,
                Sn = sn,
                ModelName = ModelName,
                LineNum = 1,
                TestValue = result,
                Standard = "CN",
                StartedAt = t,
                EndedAt = t.AddSeconds(2),
                DurationMs = 2000,
                StepCount = 1,
                SampleCount = 2
            },
            Steps = new List<TestStepRecord>
            {
                new()
                {
                    Step = TestSteps.Open, StepOrder = 1, StartedAt = t, EndedAt = t.AddSeconds(2),
                    DurationMs = 2000, StabilityMode = StabilityModes.Fixed, SampleCount = 2
                }
            },
            Samples = new List<TestSample>
            {
                new() { Step = TestSteps.Open, Stage = "Formal", Sequence = 1, ElapsedMs = 500, VoltageV = 220, PowerW = 400, VacuumKpa = 10, Quality = "Ok", SampledAt = t },
                new() { Step = TestSteps.Open, Stage = "Formal", Sequence = 2, ElapsedMs = 1000, VoltageV = 221, PowerW = 401, VacuumKpa = 11, Quality = "Ok", SampledAt = t }
            }
        };

    private TestRecord Record(
        string recId,
        string sn,
        DateTime time,
        bool ok,
        double q,
        string? snapshot = null,
        string? result = null,
        double temp = 21.0,
        double humidity = 50,
        double pressure = 101.0)
        => new()
        {
            RecId = recId,
            Sn = sn,
            ModelName = ModelName,
            LineNum = 1,
            AddTime = time,
            Unit = "L/s",
            TestQ = q,
            TestOpenPower = 400,
            TestOpenCurrent = 2,
            TestVacuum = 10,
            TestValue = result ?? (ok ? "OK" : "NG"),
            EnvTempC = temp,
            EnvHumiRh = humidity,
            EnvPressureKpa = pressure,
            SpecSnapshotJson = snapshot ?? _snapshot
        };

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
