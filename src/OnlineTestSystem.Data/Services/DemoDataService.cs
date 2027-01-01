using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>演示数据生成参数。Days / RecordsPerDay 会被限制在安全范围内，避免误操作灌爆生产库。</summary>
public sealed record DemoDataOptions(int Days = 7, int RecordsPerDay = 100, int? Seed = null);

public sealed record DemoDataResult(int Records, int Ok, int Ng, int Retests, DateTime From, DateTime To);

public sealed record DemoDataInfo(int RecordCount, DateTime? From, DateTime? To)
{
    public bool HasData => RecordCount > 0;
}

/// <summary>
/// 演示数据：按现有机型参数生成一批带 DEMO- 前缀的历史测试记录，
/// 用于历史查询、质量统计、趋势图与培训演示。这些记录不参与班次产量统计，
/// 也不会写入质量预警；可随时通过 ClearAsync 按前缀精确清除。
/// </summary>
public sealed class DemoDataService
{
    public const string SnPrefix = "DEMO-";

    private const int MaxDays = 90;
    private const int MaxRecordsPerDay = 500;

    private readonly IDbContextFactory<AppDbContext> _factory;

    public DemoDataService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<DemoDataResult> GenerateAsync(DemoDataOptions options, CancellationToken ct = default)
    {
        int days = Math.Clamp(options.Days, 1, MaxDays);
        int perDay = Math.Clamp(options.RecordsPerDay, 1, MaxRecordsPerDay);
        var rng = options.Seed.HasValue ? new Random(options.Seed.Value) : new Random();

        await using var db = await _factory.CreateDbContextAsync(ct);

        // 演示数据也要带 StepLimits：SpecSnapshot.From 会把分步限值烘干进快照，
        // 空集合会让历史详情页的规格列全变成「—」，看起来像数据缺失。
        var models = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        if (models.Count == 0)
            throw new InvalidOperationException("No model settings available for demo data.");

        var allProfiles = await db.CalibrationProfiles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        CalibrationProfile CalibrationFor(VacuumModelSetting model)
        {
            string key = TestBoxes.ProfileKey(TestBoxes.ResolveBox(model));
            return allProfiles.FirstOrDefault(x => string.Equals(x.ProfileKey, key, StringComparison.OrdinalIgnoreCase))
                   ?? allProfiles.FirstOrDefault(x => x.ProfileKey == CalibrationProfile.DefaultProfileKey)
                   ?? allProfiles.FirstOrDefault()
                   ?? new CalibrationProfile { StandardVoltage = 220 };
        }

        // 演示数据固定启用全部测试步骤，保证历史详情、能力分析与报告有完整的测量项可看。
        // 启用步骤现在来自配方本身，因此这里直接覆盖快照里的 Steps，而不去改动机型配置。
        var snapshotByModel = models.ToDictionary(
            m => m.ModelName,
            m =>
            {
                var snapshot = SpecSnapshot.From(m, CalibrationFor(m));
                snapshot.Steps = "Open,Eta1,Eta2,Eta3,Vac";
                return snapshot.ToJson();
            },
            StringComparer.OrdinalIgnoreCase);

        var records = new List<TestRecord>();
        var today = DateTime.Today;
        int sequence = 0;
        int okCount = 0, ngCount = 0, retestCount = 0;
        DateTime? firstTime = null, lastTime = null;

        for (int dayOffset = days - 1; dayOffset >= 0; dayOffset--)
        {
            var day = today.AddDays(-dayOffset);
            var start = day.AddHours(8);
            double baseSeconds = TimeSpan.FromHours(12).TotalSeconds / perDay;
            var previous = start;

            for (int i = 0; i < perDay; i++)
            {
                var model = models[(sequence + i) % models.Count];
                var time = start.AddSeconds(baseSeconds * i + baseSeconds * (rng.NextDouble() - 0.5) * 0.5);
                if (i > 0 && rng.NextDouble() < 0.05)
                    time = time.AddMinutes(10 + rng.NextDouble() * 15);
                if (time <= previous) time = previous.AddMinutes(1);

                var sn = $"{SnPrefix}{day:yyyyMMdd}-{sequence + 1:0000}";
                bool forcedNg = i % 11 == 5;
                bool ng = forcedNg || rng.NextDouble() < 0.04;
                var main = BuildRecord(model, snapshotByModel[model.ModelName], sn, time, rng, ng);
                records.Add(main);
                previous = time;
                if (main.TestValue == "OK") okCount++; else ngCount++;

                firstTime ??= time;
                lastTime = time;
                sequence++;

                // 大部分 NG 会在几分钟后复测一次并恢复 OK，用于演示一次通过率与同 SN 复测链。
                if (main.TestValue == "NG" && rng.NextDouble() < 0.7)
                {
                    var retestTime = time.AddMinutes(1 + rng.NextDouble() * 2);
                    var retest = BuildRecord(
                        model, snapshotByModel[model.ModelName], sn, retestTime, rng, forceNg: false);
                    records.Add(retest);
                    retestCount++;
                    okCount++;
                    previous = retestTime;
                    lastTime = retestTime;
                }
            }
        }

        records.Sort((a, b) => a.AddTime.CompareTo(b.AddTime));
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync(ct);

        return new DemoDataResult(
            records.Count,
            okCount,
            ngCount,
            retestCount,
            firstTime ?? DateTime.Today,
            lastTime ?? DateTime.Today);
    }

    public async Task<DemoDataInfo> GetInfoAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var query = db.TestRecords.AsNoTracking().Where(x => x.Sn.StartsWith(SnPrefix));
        int count = await query.CountAsync(ct);
        if (count == 0) return new DemoDataInfo(0, null, null);

        var from = await query.MinAsync(x => x.AddTime, ct);
        var to = await query.MaxAsync(x => x.AddTime, ct);
        return new DemoDataInfo(count, from, to);
    }

    public async Task<int> ClearAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var query = db.TestRecords.Where(x => x.Sn.StartsWith(SnPrefix));
        int count = await query.CountAsync(ct);
        if (count > 0) await query.ExecuteDeleteAsync(ct);
        return count;
    }

    private static TestRecord BuildRecord(
        VacuumModelSetting model,
        string snapshotJson,
        string sn,
        DateTime time,
        Random rng,
        bool forceNg)
    {
        double q = Sample(rng, model.QLo, model.QHi, 0.62, 0.045);
        double power = Sample(rng, model.OpenPowerLo, model.OpenPowerHi, 0.68, 0.045);
        double current = Sample(rng, model.OpenCurLo, model.OpenCurHi, 0.42, 0.05);
        double p2 = Sample(rng, model.P2Lo, model.P2Hi, 0.72, 0.045);
        double eta = Sample(rng, model.EfficLo, model.EfficHi, 0.78, 0.04);
        double vacuum = Sample(rng, model.VacuumLo, model.VacuumHi, 0.63, 0.045);

        if (forceNg)
        {
            var targets = new[] { "Q", "OpenPower", "OpenCurrent", "P2", "Eta", "Vacuum" }
                .OrderBy(_ => rng.Next())
                .Take(rng.Next(1, 3));
            foreach (var target in targets)
            {
                switch (target)
                {
                    case "Q": q = OutOfRange(rng, model.QLo, model.QHi); break;
                    case "OpenPower": power = OutOfRange(rng, model.OpenPowerLo, model.OpenPowerHi); break;
                    case "OpenCurrent": current = OutOfRange(rng, model.OpenCurLo, model.OpenCurHi); break;
                    case "P2": p2 = OutOfRange(rng, model.P2Lo, model.P2Hi); break;
                    case "Eta": eta = OutOfRange(rng, model.EfficLo, model.EfficHi); break;
                    case "Vacuum": vacuum = OutOfRange(rng, model.VacuumLo, model.VacuumHi); break;
                }
            }
        }

        double p21 = Math.Round(p2 * (0.97 + rng.NextDouble() * 0.06), 2);
        double p22 = Math.Round(p2 * (0.97 + rng.NextDouble() * 0.06), 2);
        double p23 = Math.Round(p2 * (0.97 + rng.NextDouble() * 0.06), 2);
        double eta1 = Math.Round(eta * (0.97 + rng.NextDouble() * 0.06), 2);
        double eta2 = Math.Round(eta * (0.97 + rng.NextDouble() * 0.06), 2);
        double eta3 = Math.Round(eta * (0.97 + rng.NextDouble() * 0.06), 2);

        return new TestRecord
        {
            RecId = TestRecordId.Create(),
            Sn = sn,
            ModelName = model.ModelName,
            LineNum = model.LineNum,
            MotorModel = model.MotorModel,
            ProductName = model.ProductName,
            ProductModel = model.ProductModel,
            Unit = FlowUnitConverter.Label(model.FlowUnit),
            Standard = TestStandardCatalog.CodeOf(model.Standard),
            AddTime = time,
            TestQ = Math.Round(q, 2),
            TestOpenPower = Math.Round(power, 2),
            TestOpenCurrent = Math.Round(current, 2),
            TestP2 = Math.Round(p2, 2),
            TestEta = Math.Round(eta, 2),
            TestP22 = p22,
            TestEta2 = eta2,
            TestP3 = p23,
            TestEta3 = eta3,
            TestPow1 = Math.Round(power, 2),
            TestPow2 = Math.Round(power * (0.94 + rng.NextDouble() * 0.04), 2),
            TestPow3 = Math.Round(power * (0.92 + rng.NextDouble() * 0.04), 2),
            TestCur1 = Math.Round(current, 2),
            TestCur2 = Math.Round(current * (0.94 + rng.NextDouble() * 0.04), 2),
            TestCur3 = Math.Round(current * (0.92 + rng.NextDouble() * 0.04), 2),
            TestQ1 = Math.Round(q * (0.97 + rng.NextDouble() * 0.06), 2),
            TestQ2 = Math.Round(q * (0.97 + rng.NextDouble() * 0.06), 2),
            TestQ3 = Math.Round(q * (0.97 + rng.NextDouble() * 0.06), 2),
            TestVacuum1 = Math.Round(vacuum * (0.98 + rng.NextDouble() * 0.04), 2),
            TestVacuum2 = Math.Round(vacuum * (0.98 + rng.NextDouble() * 0.04), 2),
            TestVacuum3 = Math.Round(vacuum * (0.98 + rng.NextDouble() * 0.04), 2),
            TestVacuum = Math.Round(vacuum, 2),
            ExportP = Math.Round(p2, 2),
            ExportEfficiencyPct = Math.Round(eta, 2),
            ExportEta = Math.Round(eta, 2).ToString("0.##", CultureInfo.InvariantCulture),
            TestValue = forceNg ? "NG" : "OK",
            EnvTempC = Math.Round(21.5 + (rng.NextDouble() - 0.5) * 1.6, 1),
            EnvHumiRh = Math.Round(55 + (rng.NextDouble() - 0.5) * 8, 1),
            EnvPressureKpa = Math.Round(101.3 + (rng.NextDouble() - 0.5) * 0.4, 2),
            SpecSnapshotJson = snapshotJson
        };
    }

    private static double Sample(Random rng, double lo, double hi, double centerRatio, double sigmaRatio)
    {
        double width = Width(lo, hi);
        double center = lo + width * centerRatio;
        double sigma = width * sigmaRatio;
        double value = center + Normal(rng) * sigma;
        return Math.Clamp(value, lo + width * 0.02, hi - width * 0.02);
    }

    private static double OutOfRange(Random rng, double lo, double hi)
    {
        double width = Width(lo, hi);
        double delta = width * (0.02 + rng.NextDouble() * 0.06);
        bool canGoLow = lo > 0;
        bool below = canGoLow && rng.NextDouble() < 0.45;
        return below ? Math.Max(0, lo - delta) : hi + delta;
    }

    private static double Width(double lo, double hi)
        => hi > lo ? hi - lo : Math.Max(Math.Abs(hi) * 0.3, 1.0);

    private static double Normal(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}