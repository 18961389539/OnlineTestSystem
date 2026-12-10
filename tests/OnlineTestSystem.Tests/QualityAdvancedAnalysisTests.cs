using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 专项分析服务：变更前后对比、缺陷指纹、设备事件/停机、Cpk 趋势与测量值分布。
/// 用临时 SQLite 库，走与现场一致的快照与测量项解析。
/// </summary>
public class QualityAdvancedAnalysisTests : IDisposable
{
    private const string ModelName = "ADV-MODEL";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualityAdvancedAnalysisService _service;

    public QualityAdvancedAnalysisTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_adv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "adv.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using (var db = _factory.CreateDbContext())
        {
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
            db.VacuumSettings.Add(new VacuumModelSetting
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
                VacuumHi = 50,
                UnitIsLiterPerSec = true
            });
            db.SaveChanges();
        }

        _service = new QualityAdvancedAnalysisService(_factory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结果。
        }
    }

    // ── 夹具 ─────────────────────────────────────────────────────────────

    private static string SnapshotJson(
        double qLo = 40,
        double qHi = 60,
        string profile = "Amend3a",
        bool legacyDivideMaxHBy3 = true)
    {
        var model = new VacuumModelSetting
        {
            ModelName = ModelName,
            QLo = qLo,
            QHi = qHi,
            OpenPowerLo = 0,
            OpenPowerHi = 800,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            // 启用步骤已随配方走（SpecSnapshot 从 model 读）
            EnableOpenTest = true,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = legacyDivideMaxHBy3
        };

        return SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = profile }).ToJson();
    }

    /// <summary>
    /// 构造指定执行顺序的快照。传 null 模拟 v3.4 之前的记录（JSON 里根本没有 StepOrder 字段）。
    /// </summary>
    private static string SnapshotJsonWithOrder(string? stepOrder)
    {
        var snap = SpecSnapshot.TryParse(SnapshotJson())!;
        snap.StepOrder = stepOrder;
        return snap.ToJson();
    }

    private static TestRecord Record(
        string recId,
        string sn,
        DateTime time,
        bool ok,
        double q = 50,
        double power = 400,
        double current = 2,
        double vacuum = 10,
        string? snapshot = null)
        => new()
        {
            RecId = recId,
            Sn = sn,
            ModelName = ModelName,
            LineNum = 1,
            AddTime = time,
            Unit = "L/s",
            TestQ = q,
            TestOpenPower = power,
            TestOpenCurrent = current,
            TestVacuum = vacuum,
            ExportP = 0,
            ExportEta = "0",
            TestValue = ok ? "OK" : "NG",
            SpecSnapshotJson = snapshot ?? SnapshotJson()
        };

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query(DateTime from, DateTime to)
        => new(from, to, null, null, QualityGroupBy.Day);

    // ── 变更前后对比 ─────────────────────────────────────────────────────

    [Fact]
    public async Task Changes_ComparesYieldAndItemMeanAcrossSpecVersions()
    {
        var day1 = new DateTime(2026, 12, 1, 9, 0, 0);
        var day2 = new DateTime(2026, 12, 3, 9, 0, 0);

        await SeedAsync(
            Record("B1", "SN-B1", day1, ok: true, q: 50),
            Record("B2", "SN-B2", day1.AddMinutes(5), ok: false, q: 50),
            Record("A1", "SN-A1", day2, ok: true, q: 52, snapshot: SnapshotJson(45, 55)),
            Record("A2", "SN-A2", day2.AddMinutes(5), ok: true, q: 52, snapshot: SnapshotJson(45, 55)));

        var summary = await _service.BuildAsync(Query(day1.Date, day2.Date));

        var change = Assert.Single(summary.ChangeComparisons);
        Assert.Contains(QualityStatisticsKeys.ItemFlow, change.ChangedKeys);
        Assert.Equal(2, change.BeforeCount);
        Assert.Equal(2, change.AfterCount);
        Assert.Equal(50.0, change.BeforeYieldPercent);
        Assert.Equal(100.0, change.AfterYieldPercent);
        Assert.Equal(50.0, change.YieldDeltaPoints);
        Assert.Equal(QualityStatisticsKeys.ItemFlow, change.TopItemKey);
        Assert.Equal(50, change.BeforeItemMean);
        Assert.Equal(52, change.AfterItemMean);
        Assert.Equal(20.0, change.ItemDeltaPercentOfWidth);
    }

    [Fact]
    public async Task Changes_ReportsCaliberChange_WhenLimitsAreIdentical()
    {
        // 只改真空聚合口径（max/3 → max），限值一个字都没动：
        // 现场看到的是「数据突然整列变了」，变更对比必须能指到口径上，
        // 否则会被当成设备漂移去查硬件。
        var day1 = new DateTime(2026, 12, 1, 9, 0, 0);
        var day2 = new DateTime(2026, 12, 3, 9, 0, 0);

        await SeedAsync(
            Record("B1", "SN-B1", day1, ok: true, q: 50),
            Record("B2", "SN-B2", day1.AddMinutes(5), ok: true, q: 50),
            Record("A1", "SN-A1", day2, ok: true, q: 50, snapshot: SnapshotJson(legacyDivideMaxHBy3: false)),
            Record("A2", "SN-A2", day2.AddMinutes(5), ok: true, q: 50, snapshot: SnapshotJson(legacyDivideMaxHBy3: false)));

        var summary = await _service.BuildAsync(Query(day1.Date, day2.Date));

        var change = Assert.Single(summary.ChangeComparisons);
        Assert.Contains(QualityChangeKeys.Caliber, change.ChangedKeys);
        // 限值与标定档都没变，不应误报
        Assert.DoesNotContain(QualityStatisticsKeys.ItemFlow, change.ChangedKeys);
        Assert.DoesNotContain(QualityChangeKeys.Calibration, change.ChangedKeys);
    }

    [Fact]
    public async Task Changes_ReportsStepOrderChange_WhenLimitsAndStepsAreIdentical()
    {
        // 启用集合、限值、标定档全部一样，只是把全开与全堵的先后换了：
        // 现场看到的是「数值突然整列平移」（热机与气路状态不同），
        // 变更对比必须能指到「顺序」上，而不是笼统报一句「规格快照变化」。
        var day1 = new DateTime(2026, 12, 1, 9, 0, 0);
        var day2 = new DateTime(2026, 12, 3, 9, 0, 0);

        await SeedAsync(
            Record("B1", "SN-B1", day1, ok: true, q: 50),
            Record("B2", "SN-B2", day1.AddMinutes(5), ok: true, q: 50),
            Record("A1", "SN-A1", day2, ok: true, q: 50, snapshot: SnapshotJsonWithOrder("Vac,Open")),
            Record("A2", "SN-A2", day2.AddMinutes(5), ok: true, q: 50, snapshot: SnapshotJsonWithOrder("Vac,Open")));

        var summary = await _service.BuildAsync(Query(day1.Date, day2.Date));

        var change = Assert.Single(summary.ChangeComparisons);
        Assert.Contains(QualityChangeKeys.StepOrder, change.ChangedKeys);
        Assert.DoesNotContain(QualityChangeKeys.Steps, change.ChangedKeys);
        Assert.DoesNotContain(QualityStatisticsKeys.ItemFlow, change.ChangedKeys);
    }

    [Fact]
    public async Task Changes_DoesNotSplitLegacyRecords_WhenOrderMatchesDefault()
    {
        // 老记录没有 StepOrder 字段，升级后同样的配方会显式写入默认顺序。
        // 如果比较时直接拿 null 当值，这两批数据会被判成「流程变了」，
        // 历史 Cpk 在升级那一天被硬生生截断——这是必须挡住的一次性误报。
        var day1 = new DateTime(2026, 12, 1, 9, 0, 0);
        var day2 = new DateTime(2026, 12, 3, 9, 0, 0);

        await SeedAsync(
            Record("B1", "SN-B1", day1, ok: true, q: 50, snapshot: SnapshotJsonWithOrder(null)),
            Record("B2", "SN-B2", day1.AddMinutes(5), ok: true, q: 50, snapshot: SnapshotJsonWithOrder(null)),
            Record("A1", "SN-A1", day2, ok: true, q: 50, snapshot: SnapshotJsonWithOrder("Open,Vac")),
            Record("A2", "SN-A2", day2.AddMinutes(5), ok: true, q: 50, snapshot: SnapshotJsonWithOrder("Open,Vac")));

        var summary = await _service.BuildAsync(Query(day1.Date, day2.Date));

        Assert.Empty(summary.ChangeComparisons);
    }

    // ── 缺陷指纹 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task DefectPatterns_GroupItemsFailingTogether()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);

        await SeedAsync(
            Record("R1", "SN-1", t, ok: false, q: 30, power: 900),
            Record("R2", "SN-2", t.AddMinutes(1), ok: false, q: 30, power: 400),
            Record("R3", "SN-3", t.AddMinutes(2), ok: true, q: 50, power: 400));

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.Equal(2, summary.DefectPatterns.Count);
        var both = Assert.Single(summary.DefectPatterns, x => x.ItemKeys.Count == 2);
        Assert.Contains(QualityStatisticsKeys.ItemFlow, both.ItemKeys);
        Assert.Contains(QualityStatisticsKeys.ItemPower, both.ItemKeys);
        Assert.Equal(1, both.Count);
        Assert.Equal(50.0, both.PercentOfNg);

        var single = Assert.Single(summary.DefectPatterns, x => x.ItemKeys.Count == 1);
        Assert.Equal(QualityStatisticsKeys.ItemFlow, single.ItemKeys[0]);

        var pair = Assert.Single(summary.DefectPairs);
        Assert.Equal(QualityStatisticsKeys.ItemFlow, pair.ItemA);
        Assert.Equal(QualityStatisticsKeys.ItemPower, pair.ItemB);
        Assert.Equal(1, pair.Count);
    }

    // ── 设备事件与停机 ───────────────────────────────────────────────────

    [Fact]
    public async Task DeviceEvents_AggregatesAndDowntimeUsesGaps()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);

        await SeedAsync(
            Record("R1", "SN-1", t, ok: true),
            Record("R2", "SN-2", t.AddMinutes(1), ok: true),
            Record("R3", "SN-3", t.AddMinutes(30), ok: true));

        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.DeviceEvents.AddRange(
                new DeviceEvent { Timestamp = t.AddMinutes(2), Device = nameof(DeviceKind.Io), Kind = nameof(DeviceEventKind.Disconnected), Message = "offline" },
                new DeviceEvent { Timestamp = t.AddMinutes(3), Device = nameof(DeviceKind.Io), Kind = nameof(DeviceEventKind.Disconnected), Message = "offline" },
                new DeviceEvent { Timestamp = t.AddMinutes(4), Device = nameof(DeviceKind.Electric), Kind = nameof(DeviceEventKind.Error), Message = "error" });
            await db.SaveChangesAsync();
        }

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.Equal(2, summary.DeviceEventPareto.Count);
        var io = summary.DeviceEventPareto[0];
        Assert.Equal(nameof(DeviceKind.Io), io.Device);
        Assert.Equal(nameof(DeviceEventKind.Disconnected), io.Kind);
        Assert.Equal(2, io.Count);
        Assert.Equal(66.7, io.Percent);
        Assert.Equal(100.0, summary.DeviceEventPareto[^1].CumulativePercent);

        Assert.Equal(1, summary.Downtime.StopCount);
        Assert.Equal(29.0, summary.Downtime.TotalMinutes);
        Assert.Equal(29.0, summary.Downtime.LongestMinutes);
        Assert.Equal(t.AddMinutes(1), summary.Downtime.LongestStopStart);
    }

    [Fact]
    public async Task Timeline_CombinesQualityDeviceSpecAndDowntimeWithImpact()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);

        await SeedAsync(
            Record("R1", "SN-1", t, ok: true),
            Record("R2", "SN-2", t.AddMinutes(10), ok: false, q: 70),
            Record(
                "R3", "SN-3", t.AddMinutes(40), ok: false, q: 70,
                snapshot: SnapshotJson(qHi: 70)));

        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.DeviceEvents.Add(new DeviceEvent
            {
                Timestamp = t.AddMinutes(15),
                Device = nameof(DeviceKind.Electric),
                Kind = nameof(DeviceEventKind.Error),
                Message = "meter error"
            });
            await db.SaveChangesAsync();
        }

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.True(summary.HasTimeline);
        Assert.False(summary.TimelineTruncated);
        Assert.Equal(
            summary.Timeline.OrderByDescending(x => x.At).Select(x => x.At),
            summary.Timeline.Select(x => x.At));

        var production = Assert.Single(
            summary.Timeline.Where(x => x.Kind == QualityTimelineEntryKind.Production));
        Assert.Equal(3, production.Total);
        Assert.Equal(1, production.Ok);
        Assert.Equal(2, production.Ng);
        Assert.Equal(33.3, production.YieldPercent);

        var device = Assert.Single(
            summary.Timeline.Where(x => x.Kind == QualityTimelineEntryKind.DeviceEvent));
        Assert.Equal("meter error", device.Message);
        Assert.Equal(50.0, device.BeforeYieldPercent);
        Assert.Equal(0.0, device.AfterYieldPercent);
        Assert.Equal(-50.0, device.YieldDeltaPoints);

        var spec = Assert.Single(
            summary.Timeline.Where(x => x.Kind == QualityTimelineEntryKind.SpecChange));
        Assert.Contains(QualityStatisticsKeys.ItemFlow, spec.ChangedKeys);
        Assert.Equal(2, spec.BeforeTotal);
        Assert.Equal(1, spec.AfterTotal);

        var stop = Assert.Single(
            summary.Timeline.Where(x => x.Kind == QualityTimelineEntryKind.Downtime));
        Assert.Equal(t.AddMinutes(10), stop.At);
        Assert.Equal(t.AddMinutes(40), stop.Until);
    }

    // ── Cpk / 余量趋势预测 ───────────────────────────────────────────────

    [Fact]
    public async Task TrendForecast_DetectsDecliningCpk()
    {
        var start = new DateTime(2026, 12, 1, 9, 0, 0);
        var records = new List<TestRecord>();
        double[] centers = { 50.0, 47.0, 44.0, 41.0 };

        for (int day = 0; day < centers.Length; day++)
        {
            for (int i = 0; i < 3; i++)
            {
                records.Add(Record(
                    $"R{day}-{i}",
                    $"SN-{day}-{i}",
                    start.AddDays(day).AddMinutes(i),
                    ok: true,
                    q: centers[day] + (i - 1) * 0.1));
            }
        }

        await SeedAsync(records.ToArray());

        var summary = await _service.BuildAsync(Query(start.Date, start.AddDays(centers.Length - 1).Date));
        var trend = Assert.Single(summary.TrendForecasts, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);

        Assert.Equal(4, trend.BucketCount);
        Assert.Equal(12, trend.SampleCount);
        Assert.NotNull(trend.CurrentCpk);
        Assert.NotNull(trend.ForecastCpk);
        Assert.True(trend.ForecastCpk < trend.CurrentCpk);
        Assert.True(trend.CpkDeltaPerDay < 0);
        Assert.Equal(TrendRiskLevel.High, trend.Risk);
    }

    // ── 测量值分布 ───────────────────────────────────────────────────────

    [Fact]
    public async Task Distribution_BuildsHistogramAndCountsOutOfSpec()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        double[] values = { 45, 47, 48, 49, 50, 51, 52, 54, 30 };

        var records = values
            .Select((value, index) => Record($"R{index}", $"SN-{index}", t.AddMinutes(index), ok: index != values.Length - 1, q: value))
            .ToArray();

        await SeedAsync(records);

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));
        var flow = Assert.Single(summary.Distributions, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);

        Assert.Equal(9, flow.Count);
        Assert.Equal(30, flow.Min);
        Assert.Equal(54, flow.Max);
        Assert.Equal(40, flow.Lsl);
        Assert.Equal(60, flow.Usl);
        Assert.Equal(1, flow.NgCount);
        Assert.Equal(12, flow.Bins.Count);
        Assert.Equal(9, flow.Bins.Sum(x => x.Count));
    }

    [Fact]
    public async Task EmptyRange_ReturnsEmptyWithoutThrowing()
    {
        var t = new DateTime(2026, 12, 4);

        var summary = await _service.BuildAsync(Query(t, t));

        Assert.False(summary.HasData);
        Assert.Empty(summary.ChangeComparisons);
        Assert.Empty(summary.DefectPatterns);
        Assert.Empty(summary.TrendForecasts);
        Assert.Empty(summary.Distributions);
        Assert.Equal(0, summary.Downtime.StopCount);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
