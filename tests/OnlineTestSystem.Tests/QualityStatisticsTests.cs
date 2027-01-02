using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class QualityStatisticsTests : IDisposable
{
    private const string ModelName = "QA-MODEL";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualityStatisticsService _service;

    public QualityStatisticsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "qa.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _service = new QualityStatisticsService(_factory);
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────

    private static string SnapshotJson(
        double qLo = 40,
        double qHi = 60,
        double powerHi = 800,
        bool open = true,
        bool vac = true,
        bool legacyDivideMaxHBy3 = true)
    {
        var model = new VacuumModelSetting
        {
            ModelName = ModelName,
            QLo = qLo,
            QHi = qHi,
            OpenPowerLo = 0,
            OpenPowerHi = powerHi,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            EnableOpenTest = open,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = vac,
            LegacyDivideMaxHBy3 = legacyDivideMaxHBy3
        };

        return SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
    }

    private static TestRecord Record(
        string recId,
        DateTime time,
        bool ok,
        double q = 50,
        double power = 400,
        string model = ModelName,
        string? snapshot = null,
        double vacuum = 10,
        double current = 2)
        => new()
        {
            RecId = recId,
            Sn = "SN-" + recId,
            ModelName = model,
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

    private static QualityQuery Query(
        DateTime from,
        DateTime to,
        QualityGroupBy groupBy = QualityGroupBy.Day,
        string? model = null)
        => new(from, to, model, null, groupBy);

    // ── 产量与分组 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Summary_CountsTotalsAndGroupsByDay()
    {
        var day1 = new DateTime(2026, 12, 4, 9, 0, 0);
        var day2 = new DateTime(2026, 12, 5, 9, 0, 0);

        await SeedAsync(
            Record("R1", day1, ok: true),
            Record("R2", day1.AddMinutes(1), ok: false, q: 150),
            Record("R3", day2, ok: true),
            Record("R4", day2.AddMinutes(1), ok: true));

        var summary = await _service.BuildAsync(Query(day1, day2));

        Assert.Equal(4, summary.Total);
        Assert.Equal(3, summary.Ok);
        Assert.Equal(1, summary.Ng);
        Assert.Equal(75.0, summary.YieldPercent);
        Assert.True(summary.HasData);

        Assert.Equal(2, summary.Buckets.Count);
        Assert.Equal("12-04", summary.Buckets[0].Label);
        Assert.Equal(2, summary.Buckets[0].Total);
        Assert.Equal(1, summary.Buckets[0].Ok);
        Assert.Equal(50.0, summary.Buckets[0].YieldPercent);
        Assert.Equal("12-05", summary.Buckets[1].Label);
        Assert.Equal(100.0, summary.Buckets[1].YieldPercent);
    }

    [Fact]
    public async Task Range_ExcludesRecordsOutsideTheSelectedDays()
    {
        await SeedAsync(
            Record("R1", new DateTime(2026, 12, 3, 23, 59, 59), ok: true),
            Record("R2", new DateTime(2026, 12, 4, 0, 0, 0), ok: true),
            Record("R3", new DateTime(2026, 12, 4, 23, 59, 59), ok: false, q: 150),
            Record("R4", new DateTime(2026, 12, 5, 0, 0, 0), ok: true));

        var summary = await _service.BuildAsync(Query(new DateTime(2026, 12, 4), new DateTime(2026, 12, 4)));

        // To 当天必须含到 23:59:59，否则「今天」永远查不到当班数据
        Assert.Equal(2, summary.Total);
        Assert.Equal(1, summary.Ok);
    }

    [Fact]
    public async Task ModelFilter_KeepsOnlyTheSelectedModel()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(
            Record("R1", time, ok: true),
            Record("R2", time.AddMinutes(1), ok: true, model: "OTHER-MODEL"));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date, model: ModelName));

        Assert.Equal(1, summary.Total);
        Assert.Equal(ModelName, summary.ModelName);
    }

    [Fact]
    public async Task Comparisons_UseEqualPreviousPeriodAndSameDatesLastYear()
    {
        var from = new DateTime(2026, 12, 4);
        var to = new DateTime(2026, 12, 5);

        await SeedAsync(
            // Current: 50% yield over 2 days.
            Record("C1", new DateTime(2026, 12, 4, 9, 0, 0), ok: true, q: 49),
            Record("C2", new DateTime(2026, 12, 4, 9, 1, 0), ok: false, q: 70),
            Record("C3", new DateTime(2026, 12, 5, 9, 0, 0), ok: true, q: 51),
            Record("C4", new DateTime(2026, 12, 5, 9, 1, 0), ok: false, q: 70),
            // Previous equal-length window: 2026-12-02..03, 100% yield.
            Record("P1", new DateTime(2026, 12, 2, 9, 0, 0), ok: true, q: 50),
            Record("P2", new DateTime(2026, 12, 2, 9, 1, 0), ok: true, q: 51),
            // Same dates last year: 0% yield.
            Record("Y1", new DateTime(2025, 12, 4, 9, 0, 0), ok: false, q: 70),
            Record("Y2", new DateTime(2025, 12, 4, 9, 1, 0), ok: false, q: 71),
            // Other models must not leak into selected-model comparisons.
            Record(
                "PX", new DateTime(2026, 12, 3, 9, 0, 0), ok: true,
                q: 50, model: "OTHER-MODEL"));

        var summary = await _service.BuildAsync(Query(
            from,
            to,
            model: ModelName));

        var comparison = summary.Comparisons;
        Assert.Equal(4, comparison.Current.Total);
        Assert.Equal(50.0, comparison.Current.YieldPercent);
        Assert.Equal(new DateTime(2026, 12, 2), comparison.Previous.From);
        Assert.Equal(new DateTime(2026, 12, 3), comparison.Previous.To);
        Assert.Equal(2, comparison.Previous.Total);
        Assert.Equal(100.0, comparison.Previous.YieldPercent);
        Assert.NotNull(comparison.Previous.AverageTaktSeconds);

        Assert.Equal(new DateTime(2025, 12, 4), comparison.YearAgo.From);
        Assert.Equal(new DateTime(2025, 12, 5), comparison.YearAgo.To);
        Assert.Equal(2, comparison.YearAgo.Total);
        Assert.Equal(0.0, comparison.YearAgo.YieldPercent);
    }

    [Fact]
    public async Task Shift_BucketsRollOverAtShiftStartHour()
    {
        await SeedAsync(
            Record("R1", new DateTime(2026, 12, 4, 7, 30, 0), ok: true),
            Record("R2", new DateTime(2026, 12, 4, 9, 0, 0), ok: true));

        var summary = await _service.BuildAsync(
            Query(new DateTime(2026, 12, 4), new DateTime(2026, 12, 4), QualityGroupBy.Shift),
            shiftStartHour: 8,
            shiftLengthHours: 12);

        Assert.Equal(2, summary.Buckets.Count);
        // 12 小时班次：08:00–20:00 与 20:00–08:00，07:30 属于前一天 20:00 开始的夜班
        Assert.Equal(new DateTime(2026, 12, 3, 20, 0, 0), summary.Buckets[0].Start);
        Assert.Equal(new DateTime(2026, 12, 4, 8, 0, 0), summary.Buckets[0].End);
        Assert.Equal(new DateTime(2026, 12, 4, 8, 0, 0), summary.Buckets[1].Start);
        Assert.Contains("12-03 20:00", summary.Buckets[0].Label);
    }

    [Fact]
    public async Task GroupByModel_OrdersByVolumeDescending()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(
            Record("R1", time, ok: true),
            Record("R2", time.AddMinutes(1), ok: true),
            Record("R3", time.AddMinutes(2), ok: false, q: 150, model: "OTHER-MODEL"));

        var summary = await _service.BuildAsync(
            Query(time.Date, time.Date, QualityGroupBy.Model));

        Assert.Equal(2, summary.Buckets.Count);
        Assert.Equal(ModelName, summary.Buckets[0].Key);
        Assert.Equal(2, summary.Buckets[0].Total);
        Assert.Equal("OTHER-MODEL", summary.Buckets[1].Key);
    }

    // ── NG 原因 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task NgReasons_BuildSortedParetoWithCumulativeShare()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);

        await SeedAsync(
            // Q 超上限（唯一超差项）
            Record("R1", time, ok: false, q: 150),
            Record("R2", time.AddMinutes(1), ok: false, q: 150),
            // 功率超上限（Q 正常）
            Record("R3", time.AddMinutes(2), ok: false, power: 900),
            // 既无快照、机型也不在库里：无法定位超差项
            Record("R4", time.AddMinutes(3), ok: false, model: "GONE-MODEL", snapshot: string.Empty));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        Assert.Equal(4, summary.Ng);
        Assert.Equal(4, summary.NgOccurrences);
        Assert.Equal(1, summary.NgWithoutReason);

        Assert.Equal(3, summary.NgReasons.Count);

        var first = summary.NgReasons[0];
        Assert.Equal(QualityStatisticsKeys.ItemFlow, first.Key);
        Assert.Equal(2, first.Count);
        Assert.Equal(50.0, first.Percent);
        Assert.Equal(50.0, first.CumulativePercent);

        Assert.Equal(QualityStatisticsKeys.ItemPower, summary.NgReasons[1].Key);
        Assert.Equal(75.0, summary.NgReasons[1].CumulativePercent);

        Assert.Equal(QualityStatisticsKeys.UnknownReason, summary.NgReasons[2].Key);
        Assert.Equal(100.0, summary.NgReasons[2].CumulativePercent);
    }

    [Fact]
    public async Task NgReasons_CountEveryFailedItemOfOneUnit()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);

        await SeedAsync(Record("R1", time, ok: false, q: 150, power: 900));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        Assert.Equal(1, summary.Ng);
        Assert.Equal(2, summary.NgOccurrences);
        Assert.Equal(2, summary.NgReasons.Count);
        Assert.All(summary.NgReasons, x => Assert.Equal(50.0, x.Percent));
    }

    [Fact]
    public async Task DataHealth_ReportsCompletenessAndAnalysisReadiness()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        var snapshot = SpecSnapshot.TryParse(SnapshotJson())!;
        snapshot.EnvironmentSource = "Sensor";
        snapshot.EnvironmentQuality = nameof(EnvironmentDataQuality.Measured);
        string validSnapshot = snapshot.ToJson();

        var good = Record("GOOD", time, ok: true, snapshot: validSnapshot);
        good.EnvTempC = 21;
        good.EnvHumiRh = 50;
        good.EnvPressureKpa = 101;

        var untraceable = Record(
            "TRACELESS", time.AddMinutes(1), ok: false, q: 150, snapshot: validSnapshot);
        untraceable.Sn = untraceable.RecId;
        untraceable.EnvTempC = 21;
        untraceable.EnvHumiRh = 50;
        untraceable.EnvPressureKpa = 101;

        var missing = Record(
            "MISSING", time.AddMinutes(2), ok: false, model: "GONE-MODEL",
            snapshot: string.Empty);
        missing.EnvTempC = 0;
        missing.EnvHumiRh = 0;
        missing.EnvPressureKpa = 0;

        var invalid = Record(
            "INVALID", time.AddMinutes(3), ok: false, model: "GONE-MODEL",
            snapshot: "{not-json");
        invalid.EnvTempC = 20;
        invalid.EnvHumiRh = 60;
        invalid.EnvPressureKpa = 101.3;

        await SeedAsync(good, untraceable, missing, invalid);

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));
        var health = summary.DataHealth;

        Assert.True(health.HasData);
        Assert.Equal(4, health.TotalRecords);
        Assert.Equal(3, health.TraceableRecords);
        Assert.Equal(1, health.UntraceableRecords);
        Assert.Equal(2, health.ValidSnapshotRecords);
        Assert.Equal(1, health.MissingSnapshotRecords);
        Assert.Equal(1, health.InvalidSnapshotRecords);
        Assert.Equal(2, health.UsableEnvironmentRecords);
        Assert.Equal(3, health.NgRecords);
        Assert.Equal(1, health.LocatedNgRecords);
        Assert.Equal(2, health.UnlocatedNgRecords);
        // 2 条有效快照记录 × 7 个受监控项（Open: Q/OpenPower/OpenCurrent/OpenVacuum；Vac: Vacuum/VacPower/VacCurrent）
        Assert.Equal(7, health.CapabilitySeries);
        Assert.Equal(0, health.SufficientCapabilitySeries);
        Assert.Equal(75.0, health.TraceabilityPercent);
        Assert.Equal(50.0, health.SnapshotPercent);
        Assert.Equal(50.0, health.EnvironmentPercent);
        Assert.Equal(33.3, health.NgLocationPercent);
        Assert.Equal(52.1, health.ScorePercent);
        Assert.Equal(QualityDataHealthStatus.Critical, health.Status);
    }

    // ── 过程能力 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Capability_ComputesCpkFromMovingRangeAndPpkFromOverallSigma()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        var records = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
        {
            records.Add(Record(
                $"C{i:00}",
                time.AddMinutes(i),
                ok: true,
                q: i % 2 == 0 ? 50.5 : 49.5,
                power: 400));
        }
        await SeedAsync(records.ToArray());

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        var flow = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);
        Assert.Equal(40, flow.Count);
        Assert.True(flow.EnoughSamples);
        Assert.Equal(40, flow.Lsl);
        Assert.Equal(60, flow.Usl);
        Assert.Equal(50.0, flow.Mean, 3);

        // 交替 ±0.5：移动极差恒为 1 → 组内 sigma = 1 / 1.128；
        // 整体标准差按样本口径（n-1）计算 → sqrt(40 × 0.25 / 39)
        double expectedOverall = Math.Sqrt(40 * 0.25 / 39.0);
        Assert.Equal(expectedOverall, flow.StdDevOverall, 4);
        Assert.Equal(1.0 / 1.128, flow.SigmaWithin, 4);
        Assert.Equal(20.0 / (6 * (1.0 / 1.128)), flow.Cp!.Value, 2);
        Assert.Equal(10.0 / (3 * (1.0 / 1.128)), flow.Cpk!.Value, 2);
        Assert.Equal(20.0 / (6 * expectedOverall), flow.Pp!.Value, 2);
        Assert.Equal(10.0 / (3 * expectedOverall), flow.Ppk!.Value, 2);

        // 功率恒定 → 标准差为 0，能力指数无意义，必须留空而不是给出 0 或无穷大
        var power = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemPower);
        Assert.Null(power.Cpk);
        Assert.Null(power.Ppk);
    }

    [Fact]
    public async Task Capability_SplitsBySpecSnapshot()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string oldSpec = SnapshotJson(qLo: 40, qHi: 60);
        string newSpec = SnapshotJson(qLo: 50, qHi: 70);

        await SeedAsync(
            Record("V1", time, ok: true, q: 50, snapshot: oldSpec),
            Record("V2", time.AddMinutes(1), ok: true, q: 51, snapshot: oldSpec),
            Record("V3", time.AddHours(1), ok: true, q: 60, snapshot: newSpec),
            Record("V4", time.AddHours(1).AddMinutes(1), ok: true, q: 61, snapshot: newSpec));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        var snapshotRows = summary.Capability
            .Where(x => x.ItemKey == QualityStatisticsKeys.ItemFlow)
            .OrderBy(x => x.SpecFrom)
            .ToList();

        Assert.Equal(2, snapshotRows.Count);
        Assert.Equal(2, snapshotRows[0].Count);
        Assert.Equal(40, snapshotRows[0].Lsl);
        Assert.Equal(60, snapshotRows[0].Usl);
        Assert.Equal(time, snapshotRows[0].SpecFrom);

        Assert.Equal(2, snapshotRows[1].Count);
        Assert.Equal(50, snapshotRows[1].Lsl);
        Assert.Equal(70, snapshotRows[1].Usl);
        Assert.Equal(time.AddHours(1), snapshotRows[1].SpecFrom);
    }

    [Fact]
    public async Task Capability_SplitsGroupsWhenOnlyTheCaliberChanges()
    {
        // 限值完全相同、只把真空口径从 max/3 改成 max：
        // 两组数据的绝对值不可比，必须各自成组算 Cpk，否则 σ 会被两个分布的间距撑大。
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string divided = SnapshotJson(legacyDivideMaxHBy3: true);
        string rawMax = SnapshotJson(legacyDivideMaxHBy3: false);

        await SeedAsync(
            Record("D1", time, ok: true, q: 50, snapshot: divided),
            Record("D2", time.AddMinutes(1), ok: true, q: 51, snapshot: divided),
            Record("R1", time.AddHours(1), ok: true, q: 55, snapshot: rawMax),
            Record("R2", time.AddHours(1).AddMinutes(1), ok: true, q: 56, snapshot: rawMax));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        var flowRows = summary.Capability
            .Where(x => x.ItemKey == QualityStatisticsKeys.ItemFlow)
            .OrderBy(x => x.SpecFrom)
            .ToList();

        Assert.Equal(2, flowRows.Count);
        Assert.All(flowRows, x => Assert.Equal(2, x.Count));
        Assert.Equal(time, flowRows[0].SpecFrom);
        Assert.Equal(time.AddHours(1), flowRows[1].SpecFrom);
    }

    [Fact]
    public async Task Capability_FlagsSmallSample_AndSkipsRecordsWithoutSnapshot()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);

        await SeedAsync(
            Record("L1", time, ok: true, q: 50),
            Record("L2", time.AddMinutes(1), ok: true, q: 51),
            Record("L3", time.AddMinutes(2), ok: true, q: 49),
            Record("X1", time.AddMinutes(3), ok: true, q: 50, snapshot: string.Empty),
            Record("X2", time.AddMinutes(4), ok: true, q: 52, snapshot: string.Empty));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        var flow = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);
        Assert.False(flow.EnoughSamples);
        Assert.Equal(3, flow.Count);
        Assert.Equal(40, flow.Lsl);
        Assert.Equal(60, flow.Usl);
        Assert.NotNull(flow.Cpk);
        Assert.Equal(2, summary.DataHealth.MissingSnapshotRecords);
    }

    // ── 节拍与趋势 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Takt_SeparatesLineStopsFromNormalIntervals()
    {
        var start = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(
            Record("T1", start, ok: true),
            Record("T2", start.AddSeconds(30), ok: true),
            Record("T3", start.AddSeconds(60), ok: true),
            Record("T4", start.AddSeconds(60 + 1200), ok: true));

        var summary = await _service.BuildAsync(Query(start.Date, start.Date));

        Assert.Equal(2, summary.Takt.SampleCount);
        Assert.Equal(30.0, summary.Takt.AverageSeconds);
        Assert.Equal(30.0, summary.Takt.MedianSeconds);
        Assert.Equal(1, summary.Takt.IdleCount);
        Assert.Equal(1200.0, summary.Takt.IdleSeconds);
        Assert.Equal(120.0, summary.Takt.UnitsPerHour);
    }

    [Fact]
    public async Task Takt_ReturnsEmptyForSingleRecord()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(Record("T1", time, ok: true));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        Assert.Equal(0, summary.Takt.SampleCount);
        Assert.Equal(0.0, summary.Takt.UnitsPerHour);
    }

    [Fact]
    public async Task Trend_ComparesSecondHalfWithFirstHalf()
    {
        var start = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(
            Record("N1", start, ok: false, q: 150),
            Record("N2", start.AddMinutes(1), ok: false, q: 150),
            Record("N3", start.AddHours(1), ok: true),
            Record("N4", start.AddHours(1).AddMinutes(1), ok: true));

        var summary = await _service.BuildAsync(Query(start.Date, start.Date));

        Assert.Equal(100.0, summary.TrendDeltaPoints);
    }

    [Fact]
    public async Task Summary_FiltersRecordsByStandard()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        var cn = Record("S-CN", time, ok: true);
        cn.Standard = "CN";
        var eu = Record("S-EU", time.AddMinutes(1), ok: false, q: 150);
        eu.Standard = "EU";
        var us = Record("S-US", time.AddMinutes(2), ok: true);
        us.Standard = "US";
        await SeedAsync(cn, eu, us);

        var all = await _service.BuildAsync(Query(time.Date, time.Date));
        Assert.Equal(3, all.Total);
        Assert.Null(all.Standard);

        var usSummary = await _service.BuildAsync(new QualityQuery(time.Date, time.Date, Standard: "US"));
        Assert.Equal(1, usSummary.Total);
        Assert.Equal(1, usSummary.Ok);
        Assert.Equal("US", usSummary.Standard);

        var euSummary = await _service.BuildAsync(new QualityQuery(time.Date, time.Date, Standard: "EU"));
        Assert.Equal(1, euSummary.Total);
        Assert.Equal(1, euSummary.Ng);
    }

    [Fact]
    public async Task EmptyRange_ReturnsSummaryWithoutData()
    {
        var summary = await _service.BuildAsync(Query(new DateTime(2026, 12, 4), new DateTime(2026, 12, 4)));

        Assert.False(summary.HasData);
        Assert.Equal(0, summary.Total);
        Assert.Empty(summary.Buckets);
        Assert.Empty(summary.NgReasons);
        Assert.Empty(summary.Capability);
        Assert.Equal(0.0, summary.YieldPercent);
    }

    // ── SQL 聚合与缓存 ─────────────────────────────────────────────────────

    [Fact]
    public async Task HourBuckets_AreAggregatedPerHour()
    {
        var start = new DateTime(2026, 12, 4, 9, 15, 0);
        await SeedAsync(
            Record("H1", start, ok: true),
            Record("H2", start.AddMinutes(10), ok: false, q: 150),
            Record("H3", start.AddHours(1), ok: true));

        var summary = await _service.BuildAsync(Query(start.Date, start.Date, QualityGroupBy.Hour));

        Assert.Equal(3, summary.Total);
        Assert.Equal(2, summary.Buckets.Count);

        var first = summary.Buckets[0];
        Assert.Equal("202612040900", first.Key);
        Assert.Equal("12-04 09:00", first.Label);
        Assert.Equal(new DateTime(2026, 12, 4, 9, 0, 0), first.Start);
        Assert.Equal(new DateTime(2026, 12, 4, 10, 0, 0), first.End);
        Assert.Equal(2, first.Total);
        Assert.Equal(1, first.Ok);
        Assert.Equal(1, first.Ng);

        var second = summary.Buckets[1];
        Assert.Equal("202612041000", second.Key);
        Assert.Equal(1, second.Total);
        Assert.Equal(1, second.Ok);
    }

    [Fact]
    public async Task Summary_CountsOkCaseInsensitivelyFromSqlAggregate()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        var lower = Record("OK1", time, ok: true);
        lower.TestValue = "ok";
        var mixed = Record("OK2", time.AddMinutes(1), ok: true);
        mixed.TestValue = "Ok";
        await SeedAsync(lower, mixed, Record("NG1", time.AddMinutes(2), ok: false, q: 150));

        var summary = await _service.BuildAsync(Query(time.Date, time.Date));

        Assert.Equal(3, summary.Total);
        Assert.Equal(2, summary.Ok);
        Assert.Equal(1, summary.Ng);
        Assert.Equal(1, summary.Buckets.Single().Ng);
    }

    [Fact]
    public async Task Summary_IsCachedUntilNewRecordsChangeTheDataVersion()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(
            Record("R1", time, ok: true),
            Record("R2", time.AddMinutes(1), ok: false, q: 150));
        var query = Query(time.Date, time.Date);

        var first = await _service.BuildAsync(query);
        var second = await _service.BuildAsync(query);

        // 数据没变：反复进出页签直接命中缓存，不重新扫库/重算
        Assert.Same(first, second);
        Assert.Equal(2, first.Total);

        // 落库新记录后最大 AddTime 变化，缓存失效并重算
        await SeedAsync(Record("R3", time.AddMinutes(2), ok: true));
        var third = await _service.BuildAsync(query);

        Assert.NotSame(first, third);
        Assert.Equal(3, third.Total);
        Assert.Equal(2, third.Ok);
    }

    [Fact]
    public async Task Cache_KeepsDifferentQueryConditionsApart()
    {
        var time = new DateTime(2026, 12, 4, 10, 0, 0);
        await SeedAsync(
            Record("R1", time, ok: true),
            Record("R2", time.AddHours(11), ok: false, q: 150));

        var byDay = await _service.BuildAsync(Query(time.Date, time.Date, QualityGroupBy.Day));
        var byHour = await _service.BuildAsync(Query(time.Date, time.Date, QualityGroupBy.Hour));
        var byShift = await _service.BuildAsync(
            Query(time.Date, time.Date, QualityGroupBy.Shift), shiftStartHour: 8, shiftLengthHours: 12);

        Assert.NotSame(byDay, byHour);
        Assert.NotSame(byHour, byShift);
        Assert.Single(byDay.Buckets);
        Assert.Equal(2, byHour.Buckets.Count);
        Assert.Equal(2, byShift.Buckets.Count);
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
}
