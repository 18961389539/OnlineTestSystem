using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>原始采样曲线：六类数据实体、压缩归档、数据库索引/查询与两次测试对比。</summary>
public class TestRunRawDataTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public TestRunRawDataTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_raw_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "raw.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task Repository_SavesAndLoadsRawRunAndIsIdempotent()
    {
        var data = BuildRun("RAW-001", "SN-1", "OK", power: 690, vacuum: 10);
        await _repo.SaveTestRunAsync(data);
        await _repo.SaveTestRunAsync(data); // 重复保存不得重复插入

        var run = await _repo.GetTestRunAsync("RAW-001");
        Assert.NotNull(run);
        Assert.Equal("OK", run!.TestValue);
        Assert.Equal(2, run.SampleCount);
        Assert.Equal(0, run.AbnormalSampleCount);
        Assert.Equal(1, run.StepCount);

        var loaded = await _repo.GetTestRunDataAsync("RAW-001");
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Samples.Count);
        Assert.Single(loaded.Steps);
        Assert.Single(loaded.Events);
        Assert.NotNull(loaded.Calculation);
        Assert.NotNull(loaded.Device);
        Assert.Equal("Amend3a", loaded.Calculation!.CalibrationProfile);
        Assert.Equal("PA63000", loaded.Device!.SupplyDevice);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TestRuns.CountAsync());
        Assert.Equal(2, await db.TestSamples.CountAsync());
        Assert.Equal(1, await db.TestStepRecords.CountAsync());
    }

    [Fact]
    public async Task Repository_ComparesOkAndNgRuns()
    {
        await _repo.SaveTestRunAsync(BuildRun("CMP-OK", "SN-OK", "OK", power: 690, vacuum: 10));
        await _repo.SaveTestRunAsync(BuildRun("CMP-NG", "SN-NG", "NG", power: 820, vacuum: 14, abnormal: true));

        var comparison = await _repo.CompareTestRunsAsync("CMP-OK", "CMP-NG");

        Assert.NotNull(comparison);
        Assert.Equal("OK", comparison!.ResultA);
        Assert.Equal("NG", comparison.ResultB);
        Assert.Equal(690, comparison.MeanPowerA!.Value, 2);
        Assert.Equal(820, comparison.MeanPowerB!.Value, 2);
        Assert.Equal(130, comparison.MaxPowerDeltaW!.Value, 2);
        Assert.Equal(4, comparison.MaxVacuumDeltaKpa!.Value, 2);
        Assert.True(comparison.AbnormalSamplesB > 0);
        var step = Assert.Single(comparison.Steps);
        Assert.Equal(TestSteps.Open, step.Step);
    }

    [Fact]
    public async Task FindComparisonRun_PrefersOppositeResultOfSameModel()
    {
        await _repo.SaveTestRunAsync(BuildRun("F-OK", "SN-A", "OK", 690, 10));
        await _repo.SaveTestRunAsync(BuildRun("F-NG", "SN-B", "NG", 800, 12));
        var record = new TestRecord { RecId = "F-OK", Sn = "SN-A", ModelName = "RAW-MODEL", TestValue = "OK" };

        var candidate = await _repo.FindComparisonRunAsync(record);

        Assert.NotNull(candidate);
        Assert.Equal("F-NG", candidate!.RecId);
        Assert.Equal("NG", candidate.TestValue);
    }

    [Fact]
    public async Task ArchiveStore_SavesCompressedFileAndLoadsRoundTrip()
    {
        string dir = Path.Combine(_tempDir, "archives");
        var store = new TestRunArchiveStore(dir);
        var data = BuildRun("ARC-001", "SN-ARC", "OK", 690, 10);

        await store.SaveAsync(data);

        Assert.False(string.IsNullOrWhiteSpace(data.Run.ArchivePath));
        Assert.True(data.Run.ArchiveBytes > 0);
        Assert.False(string.IsNullOrWhiteSpace(data.Run.ArchiveSha256));
        string path = Path.Combine(dir, data.Run.ArchivePath);
        Assert.True(File.Exists(path));
        // GZip 文件魔数 1F 8B
        byte[] fileBytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0x1F, 0x8B }, fileBytes.Take(2).ToArray());
        // 哈希与字节数是边写边算的，必须与落盘文件一致
        Assert.Equal(fileBytes.Length, data.Run.ArchiveBytes);
        Assert.Equal(
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fileBytes)).ToLowerInvariant(),
            data.Run.ArchiveSha256);

        var loaded = await store.LoadAsync(data.Run.ArchivePath);
        Assert.NotNull(loaded);
        Assert.Equal("ARC-001", loaded!.Run.RecId);
        Assert.Equal(2, loaded.Samples.Count);
        Assert.Single(loaded.Steps);
        Assert.Single(loaded.Events);
        Assert.NotNull(loaded.Calculation);
        Assert.NotNull(loaded.Device);
    }

    [Fact]
    public async Task Engine_CapturesRawSamplesEventsStepsAndSnapshots()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = new VacuumModelSetting
        {
            ModelName = "RAW-ENGINE",
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 1.0,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0;
            limit.PowerHi = 1_000_000;
            limit.CurLo = 0;
            limit.CurHi = 1_000;
            limit.QLo = 0;
            limit.QHi = 1_000_000;
            limit.VacLo = 0;
            limit.VacHi = 1_000_000;
            limit.P2Lo = 0;
            limit.P2Hi = 1_000_000;
            limit.EfficLo = 0;
            limit.EfficHi = 1_000_000;
        }

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        string archiveDir = Path.Combine(_tempDir, "engine_archives");
        var electric = new StableElectricMeter();
        var pressure = new StablePressureMeter();
        var engine = new TestEngine(hw.IO, pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(archiveDir)
        };
        var logs = new List<string>();
        engine.LogMessage += msg => logs.Add(msg);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        TestRunData? callbackData = null;
        engine.TestRunCompletedAsync += data =>
        {
            callbackData = data;
            return Task.CompletedTask;
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.True(record != null, $"record null; phase={engine.CurrentSnapshot.Phase}; msg={engine.CurrentSnapshot.StepMessage}; logs={string.Join(" | ", logs)}");

        // 原始数据归档与入表在后台队列：放行不等待它，测试断言前显式等队列清空。
        await engine.FlushRawDataAsync();

        Assert.NotNull(engine.LastTestRunData);
        Assert.NotNull(callbackData);
        var data = callbackData!;
        Assert.Equal(record!.RecId, data.Run.RecId);
        Assert.Equal("OK", data.Run.TestValue);
        Assert.Contains(data.Samples, x => x.Stage == "Stability" && x.VoltageV.HasValue);
        Assert.Contains(data.Samples, x => x.Stage == "Formal" && x.PowerW.HasValue && x.VacuumKpa.HasValue);
        Assert.All(data.Samples, x => Assert.NotNull(x.AmbientTempC));
        var step = Assert.Single(data.Steps);
        Assert.Equal(TestSteps.Open, step.Step);
        Assert.Equal(StabilityModes.Fixed, step.StabilityMode);
        Assert.True(step.DurationMs > 0);
        Assert.Contains(data.Events, x => x.Category == "DeviceAction" && x.Action == "IOChannel");
        Assert.Contains(data.Events, x => x.Category == "Supply" && x.Action == "Start");
        Assert.Contains(data.Events, x => x.Category == "Supply" && x.Action == "Stop");
        Assert.NotNull(data.Calculation);
        Assert.Equal("Amend3a", data.Calculation!.CalibrationProfile);
        Assert.False(string.IsNullOrWhiteSpace(data.Calculation.CalibratedResultJson));
        Assert.NotNull(data.Device);
        // 交流供电由 HEC-1110（PA63000 协议）程控输出。
        Assert.Equal("HEC-1110", data.Device!.SupplyDevice);
        Assert.False(string.IsNullOrWhiteSpace(data.Run.ArchivePath));
        Assert.True(File.Exists(Path.Combine(archiveDir, data.Run.ArchivePath)));
    }

    [Fact]
    public async Task Repository_BatchInsertsManySamples_WithNullsAndTimestamps()
    {
        var data = BuildRun("BATCH-001", "SN-BATCH", "OK", 690, 10);
        var started = new DateTime(2026, 12, 30, 9, 0, 0);
        for (int i = 1; i <= 400; i++)
        {
            data.Samples.Add(new TestSample
            {
                Step = TestSteps.Open,
                Stage = i % 3 == 0 ? "Stability" : "Formal",
                Sequence = i,
                ElapsedMs = i * 25,
                VoltageV = i % 5 == 0 ? null : 220.5,
                CurrentA = 3.45,
                PowerW = 600 + i,
                VacuumKpa = i % 7 == 0 ? null : 10.25,
                Quality = i % 11 == 0 ? "Abnormal" : "Ok",
                QualityReason = i % 11 == 0 ? "StabilityTimeout" : string.Empty,
                Discarded = i % 11 == 0,
                SampledAt = started.AddMilliseconds(i * 25)
            });
        }

        await _repo.SaveTestRunAsync(data);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(402, await db.TestSamples.CountAsync(x => x.RunRecId == "BATCH-001"));

        var loaded = await _repo.GetTestRunDataAsync("BATCH-001");
        Assert.NotNull(loaded);
        Assert.Equal(402, loaded!.Samples.Count);
        var sample = loaded.Samples.Single(x => x.Stage == "Formal" && x.Sequence == 5);
        Assert.Null(sample.VoltageV); // null 必须原样落库，不能变成 0
        Assert.Equal(3.45, sample.CurrentA);
        Assert.Equal(started.AddMilliseconds(125), sample.SampledAt);
        var abnormal = loaded.Samples.Where(x => x.Sequence % 11 == 0).ToList();
        Assert.Equal(36, abnormal.Count);
        Assert.All(abnormal, x => Assert.True(x.Discarded));
        // 运行摘要计数由保存时重算，必须与批量写入的行数一致
        Assert.Equal(402, loaded.Run.SampleCount);
        Assert.Equal(36, loaded.Run.AbnormalSampleCount);
    }

    [Fact]
    public async Task Repository_DataQualityReportAndProcessedValues_RoundTrip()
    {
        var data = BuildRun("DQ-001", "SN-DQ", "OK", 690, 10);
        var sample = data.Samples[1];
        sample.PowerW = 9999;
        sample.ProcessedPowerW = 690;
        sample.Quality = "Rejected";
        sample.Discarded = true;
        sample.DiscardReason = "Spike;MadOutlier(z=120)";
        sample.DataQualityFlags = "Spike, MadOutlier";
        var options = DataQualityOptions.Default with
        {
            FormalMethod = DataQualityMethod.TrimmedMean,
            MadThreshold = 4.5
        };
        data.DataQuality = new DataQualityReport
        {
            FormalMethod = options.FormalMethod,
            Options = options,
            IsValidJudgement = true,
            Alarms =
            {
                new DataQualityAlarm("SensorFrozen", "Power", TestSteps.Open, "Formal",
                    DataQualityCodes.SeverityCritical, "frozen", "maxIdentical=4")
            }
        };
        data.Calculation!.DataQualityJson = DataQualityReportJson.Serialize(data.DataQuality);

        await _repo.SaveTestRunAsync(data);
        var loaded = await _repo.GetTestRunDataAsync("DQ-001");

        Assert.NotNull(loaded);
        Assert.NotNull(loaded!.DataQuality);
        Assert.Equal(DataQualityMethod.TrimmedMean, loaded.DataQuality!.FormalMethod);
        Assert.Equal(4.5, loaded.DataQuality.Options.MadThreshold);
        var frozen = Assert.Single(loaded.DataQuality.Alarms);
        Assert.Equal("SensorFrozen", frozen.Code);

        var loadedSample = loaded.Samples.Single(x => x.Stage == "Formal");
        Assert.Equal(9999, loadedSample.PowerW);
        Assert.Equal(690, loadedSample.ProcessedPowerW);
        Assert.True(loadedSample.Discarded);
        Assert.Equal("Spike, MadOutlier", loadedSample.DataQualityFlags);
        Assert.Contains("Spike", loadedSample.DiscardReason);
    }

    private static TestRunData BuildRun(
        string recId, string sn, string result, double power, double vacuum, bool abnormal = false)
    {
        var started = new DateTime(2026, 12, 30, 9, 0, 0);
        return new TestRunData
        {
            Run = new TestRun
            {
                RecId = recId,
                Sn = sn,
                ModelName = "RAW-MODEL",
                LineNum = 1,
                TestValue = result,
                Standard = "CN",
                StartedAt = started,
                EndedAt = started.AddSeconds(5),
                DurationMs = 5000,
                StepCount = 1,
                SampleCount = 2,
                AbnormalSampleCount = abnormal ? 1 : 0
            },
            Steps = new List<TestStepRecord>
            {
                new()
                {
                    Step = TestSteps.Open,
                    StepOrder = 1,
                    StartedAt = started,
                    EndedAt = started.AddSeconds(2),
                    DurationMs = 2000,
                    StabilityMode = StabilityModes.AdaptiveStable,
                    StabilityElapsedMs = 1200,
                    StabilityStable = true,
                    SampleCount = 2,
                    AbnormalSampleCount = abnormal ? 1 : 0
                }
            },
            Samples = new List<TestSample>
            {
                new()
                {
                    Step = TestSteps.Open, Stage = "Stability", Sequence = 1, ElapsedMs = 300,
                    VoltageV = 220, CurrentA = 3.45, PowerW = power, FrequencyHz = 50,
                    RawPressureKpa = vacuum, VacuumKpa = vacuum, FlowLps = 50, InletPowerW = 100,
                    InletEfficiencyPct = 60, AmbientTempC = 20, AmbientHumidityRh = 60,
                    AmbientPressureKpa = 101.3, Quality = "Ok", SampledAt = started
                },
                new()
                {
                    Step = TestSteps.Open, Stage = "Formal", Sequence = 1, ElapsedMs = 1500,
                    VoltageV = 220, CurrentA = 3.45, PowerW = power, FrequencyHz = 50,
                    RawPressureKpa = vacuum, VacuumKpa = vacuum, FlowLps = 50, InletPowerW = 100,
                    InletEfficiencyPct = 60, AmbientTempC = 20, AmbientHumidityRh = 60,
                    AmbientPressureKpa = 101.3,
                    Quality = abnormal ? "Abnormal" : "Ok",
                    QualityReason = abnormal ? "StabilityTimeout" : string.Empty,
                    SampledAt = started.AddSeconds(1)
                }
            },
            Events = new List<TestEvent>
            {
                new()
                {
                    Step = TestSteps.Open, ElapsedMs = 100, Category = "DeviceAction",
                    Action = "IOChannel", Detail = "Y3=ON", Success = true, OccurredAt = started
                }
            },
            Calculation = new TestCalculationSnapshot
            {
                CalibrationProfile = "Amend3a",
                CalibrationVersion = "v1-test",
                ReferenceVoltage = 220,
                MeasuredVoltage = 220,
                FormulaVersion = "IEC/ASTM-CN",
                EnvironmentJson = "{}",
                RawSampleJson = "{}",
                CalibratedResultJson = "{}"
            },
            Device = new TestDeviceSnapshot
            {
                SupplyMode = "Programmable",
                SupplyDevice = "PA63000",
                SetVoltage = 220,
                SetFrequencyHz = 50,
                MeasuredVoltage = 220,
                SerialNumber = "63001",
                CalibrationProfile = "Amend3a"
            }
        };
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class StableElectricMeter : IElectricMeter
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<ElectricReading?>(new ElectricReading(220, 3.45, 690, 50));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StablePressureMeter : IPressureMeter
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<double?> ReadPressureAsync(CancellationToken ct = default)
            => Task.FromResult<double?>(10.0);
        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default)
            => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
