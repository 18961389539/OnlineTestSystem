using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.DataGen;

internal sealed record SimRunStats(
    int Inserted,
    int Units,
    int Ok,
    int Ng,
    int Retests,
    int Untraceable,
    int Events,
    int ClearedRecords,
    int ClearedEvents,
    int ClearedAlerts,
    DateTime From,
    DateTime To,
    long DbBytes);

/// <summary>
/// 仿真数据生成器：按现场节奏造一段可分析的历史数据。
///
/// 目标是让质量统计页的每个板块都有真实感，而不是随机噪声：
/// · 双班 22 小时投产、周末减量、偶发停线(&gt;10min)，让节拍/UPK/停线有东西可算；
/// · 规格快照分三个版本（逐期收紧/放宽限值），让「变更前后对比」「按版本分组的过程能力」成立；
/// · 温湿度与气压按季节+日内波动生成，并对 Q/Eta 施加弱相关，让环境相关性有非零 r；
/// · NG 以「可归因成因」为主（单项超差 / 组合超差 / 批量缺陷簇），并给 72% 的 NG 配复测链；
/// · 最早 8% 的日期不写规格快照，用来覆盖旧数据的回退口径与数据健康度告警；
/// · 少量记录故意不带条码，用来暴露「一次通过率不可用」的分支。
/// 生成完成后可再跑一次 SPC 预警扫描，把预警列表与状态分布也铺满。
/// </summary>
internal sealed class SimDataGenerator
{
    internal const string SnPrefix = "SIM-";
    internal const string EventMarker = "[SIM] ";

    private const int MaxBatch = 4096;

    private static readonly string[][] Patterns =
    [
        ["Q"],
        ["Eta"],
        ["P2"],
        ["Vacuum"],
        ["OpenPower"],
        ["OpenCurrent"],
        ["Q", "P2"],
        ["Eta", "Vacuum"],
        ["Q", "Eta"],
        ["OpenPower", "OpenCurrent"],
        ["Eta", "P2"],
        ["Q", "Vacuum"]
    ];

    private readonly IDbContextFactory<AppDbContext> _factory;
    private long _recSeq;

    public SimDataGenerator(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<SimRunStats> RunAsync(SimOptions o, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=OFF;", ct);

        var modelSettings = await db.VacuumSettings.AsNoTracking()
            .OrderBy(x => x.Id).Take(o.Models).ToListAsync(ct);
        if (modelSettings.Count == 0)
            throw new InvalidOperationException("vacuumset is empty - start the app once so the default models get seeded.");

        var profiles = await db.CalibrationProfiles.AsNoTracking().ToListAsync(ct);
        if (profiles.Count == 0)
            profiles =
            [
                new CalibrationProfile { ProfileKey = CalibrationProfile.BoxBProfileKey, StandardVoltage = 220 },
                new CalibrationProfile { ProfileKey = CalibrationProfile.BoxAProfileKey, StandardVoltage = 120 }
            ];

        int clearedRecords = 0, clearedEvents = 0, clearedAlerts = 0;
        if (!o.KeepExisting)
        {
            (clearedRecords, clearedEvents, clearedAlerts) = await ClearAsync(
                db, modelSettings.Select(m => m.ModelName).ToList(),
                DateTime.Today.AddDays(-(o.Days - 1)), ct);
        }

        var rng = new Random(o.Seed);
        var plans = BuildPlans(modelSettings, profiles, o, rng);

        var today = DateTime.Today;
        var firstDay = today.AddDays(-(o.Days - 1));
        var stopAt = DateTime.Now.AddMinutes(-1);
        int eraCut1 = (int)Math.Round(o.Days * 0.42);
        int eraCut2 = (int)Math.Round(o.Days * 0.76);
        int legacyDays = (int)Math.Round(o.Days * Math.Clamp(o.LegacyPercent, 0, 50) / 100.0);

        var records = new List<TestRecord>(MaxBatch);
        var events = new List<DeviceEvent>(256);

        int inserted = 0, units = 0, ok = 0, ng = 0, retests = 0, untraceable = 0;
        DateTime? firstTime = null, lastTime = null;
        int startupPenalty = 0;
        int clusterRemaining = 0;
        string[]? clusterPattern = null;

        for (int dayIndex = 0; dayIndex < o.Days; dayIndex++)
        {
            var day = firstDay.AddDays(dayIndex);

            int era = dayIndex < eraCut1 ? 0 : dayIndex < eraCut2 ? 1 : 2;
            bool legacy = dayIndex < legacyDays;

            // 三班连续生产：周末只降量不停线，否则「空闲时长」会被夜间停班和休息日灌满，
            // 掩盖真正由停线事件造成的异常。
            int planned = o.PerDay;
            if (day.DayOfWeek == DayOfWeek.Saturday) planned = (int)(planned * 0.90);
            if (day.DayOfWeek == DayOfWeek.Sunday && !o.IncludeSunday) planned = (int)(planned * 0.80);
            planned = Math.Max(20, (int)(planned * (0.92 + rng.NextDouble() * 0.16)));

            double slotSeconds = 23.4 * 3600 / planned;
            var cursor = day;
            var dayEnd = day.AddDays(1).AddSeconds(-1);
            int lotRemaining = 0, lot = 0;
            DateTime lastStamp = day;

            for (int i = 0; i < planned; i++)
            {
                // 节拍抖动控制在 ±30%：再大就会让「相邻两台 > 10min」误判成停线，
                // 把真正的一次停线淹没在噪声里。
                cursor = cursor.AddSeconds(slotSeconds * (0.70 + rng.NextDouble() * 0.60));

                // 偶发停线：只有间隔 > 10min 才会被节拍统计单独计为停线，同时给后几台加开机不良
                if (rng.NextDouble() < 0.0022)
                {
                    cursor = cursor.AddMinutes(12 + rng.NextDouble() * 35);
                    startupPenalty = 3;
                }

                // 时间必须单调递增：后面的统计全部按 AddTime 排序算节拍，
                // 一旦出现倒序就会凭空多出一段「停线」。
                if (cursor > dayEnd) cursor = dayEnd;
                if (cursor <= lastStamp) cursor = lastStamp.AddSeconds(1 + rng.NextDouble() * 2);

                // 不写未来时间：最后一班如果排到了「现在」之后就直接截断，
                // 否则这些记录当天的统计看不到（页面区间是整天）。
                if (cursor > stopAt) break;

                var time = cursor;
                lastStamp = time;

                if (lotRemaining <= 0)
                {
                    lot = rng.Next(plans.Count);
                    lotRemaining = 25 + rng.Next(70);
                }
                lotRemaining--;

                var plan = plans[lot];
                var snapshot = plan.Eras[era];
                var profileKey = PickProfile(plan, rng);

                bool inEpisode = dayIndex >= plan.EpisodeStart
                                 && dayIndex < plan.EpisodeStart + plan.EpisodeDays;

                double ngRate = o.BaseNgRate * plan.NgFactor
                                * (inEpisode ? 2.6 : 1.0)
                                * (startupPenalty > 0 ? 1.9 : 1.0);
                if (startupPenalty > 0) startupPenalty--;

                bool forceNg;
                string[] pattern;
                if (clusterRemaining > 0)
                {
                    clusterRemaining--;
                    forceNg = true;
                    pattern = clusterPattern ?? Patterns[0];
                }
                else if (rng.NextDouble() < 0.004)
                {
                    clusterRemaining = 4 + rng.Next(6);
                    clusterPattern = Patterns[rng.Next(Patterns.Length)];
                    forceNg = true;
                    pattern = clusterPattern;
                }
                else
                {
                    forceNg = rng.NextDouble() < ngRate;
                    pattern = Patterns[rng.Next(Patterns.Length)];
                }

                double driftQ = plan.DriftQ * (dayIndex / (double)o.Days);
                double driftEta = plan.DriftEta * (dayIndex / (double)o.Days);
                double etaShift = inEpisode ? -1.0 : 0.0;

                var env = SampleEnvironment(rng, dayIndex, time);

                // 条码只决定「有没有 SN」，复测必须复用同一个 SN，
                // 否则一次通过率与复测链归并不到一起（每台都会被当成独立产品）。
                string sn;
                if (rng.NextDouble() > 0.02)
                {
                    string token = plan.Model.ModelName.Replace("-", string.Empty, StringComparison.Ordinal);
                    sn = $"{SnPrefix}{token}-{time:yyyyMMdd}-{Interlocked.Increment(ref _recSeq):000000}";
                }
                else
                {
                    sn = " ";
                    untraceable++;
                }

                var record = BuildRecord(
                    plan, snapshot, era, profileKey, time, rng, legacy, sn,
                    driftQ, driftEta, etaShift, env, forceNg, pattern);

                records.Add(record);
                units++;
                if (record.TestValue == "OK") ok++; else ng++;
                firstTime ??= time;
                lastTime = time;

                // 复测链：同 SN 再测一次，给一次通过率 / 复测挽回率提供分组依据
                if (record.TestValue == "NG" && sn != " " && rng.NextDouble() < 0.72)
                {
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var retestTime = time.AddMinutes(1 + rng.NextDouble() * (2.5 + pass * 2));
                        bool stillNg = rng.NextDouble() < (pass == 0 ? 0.18 : 0.12);
                        var retest = BuildRecord(
                            plan, snapshot, era, profileKey, retestTime, rng, legacy, sn,
                            driftQ, driftEta, etaShift, env, stillNg,
                            stillNg ? Patterns[rng.Next(Patterns.Length)] : Patterns[0]);

                        records.Add(retest);
                        retests++;
                        if (retest.TestValue == "OK") ok++; else ng++;
                        lastTime = retestTime;

                        if (!stillNg || rng.NextDouble() > 0.5) break;
                    }
                }

                if (records.Count >= MaxBatch)
                {
                    inserted += records.Count;
                    db.TestRecords.AddRange(records);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    records.Clear();
                }
            }

            await AppendDayEventsAsync(events, day, rng, ct);
        }

        if (records.Count > 0)
        {
            inserted += records.Count;
            db.TestRecords.AddRange(records);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            records.Clear();
        }

        if (events.Count > 0)
        {
            db.DeviceEvents.AddRange(events);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", ct);

        long bytes = 0;
        try
        {
            var path = db.Database.GetDbConnection().DataSource;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) bytes = new FileInfo(path).Length;
        }
        catch
        {
            // 统计不到文件大小不影响生成结果
        }

        return new SimRunStats(
            inserted, units, ok, ng, retests, untraceable, events.Count,
            clearedRecords, clearedEvents, clearedAlerts,
            firstTime ?? today, lastTime ?? today, bytes);
    }

    // ── 清理 ─────────────────────────────────────────────────────────────

    private static async Task<(int Records, int Events, int Alerts)> ClearAsync(
        AppDbContext db, IReadOnlyList<string> modelNames, DateTime from, CancellationToken ct)
    {
        int records = await db.TestRecords
            .Where(x => x.Sn.StartsWith(SnPrefix))
            .ExecuteDeleteAsync(ct);

        // 无条码的仿真记录 SN 存的是一个空格（读取侧 Trim 后视为不可追溯），
        // 这里按精确值回收，不会碰到真实记录里同样没有条码的行。
        int blank = await db.TestRecords
            .Where(x => x.Sn == " ")
            .ExecuteDeleteAsync(ct);

        int events = await db.DeviceEvents
            .Where(x => x.Message.StartsWith(EventMarker))
            .ExecuteDeleteAsync(ct);

        // 预警是对记录的派生结论：记录被重灌后，针对同一批机型/同区间的旧预警
        // 已经没有依据，留着只会让「确认/处置」历史与新数据对不上。
        int alerts = await db.QualityAlerts
            .Where(x => x.DetectedAt >= from && modelNames.Contains(x.ModelName))
            .ExecuteDeleteAsync(ct);

        return (records + blank, events, alerts);
    }

    // ── 机型计划与规格版本 ────────────────────────────────────────────────

    private sealed class ModelPlan
    {
        public required VacuumModelSetting Model { get; init; }
        public required SpecSnapshot[] Eras { get; init; }
        public required Dictionary<(int Era, string Profile), string> Json { get; init; }
        public required string[] ProfileKeys { get; init; }
        public double NgFactor { get; init; }
        public double DriftQ { get; init; }
        public double DriftEta { get; init; }
        public int EpisodeStart { get; init; }
        public int EpisodeDays { get; init; }
    }

    private static List<ModelPlan> BuildPlans(
        IReadOnlyList<VacuumModelSetting> models,
        IReadOnlyList<CalibrationProfile> profiles,
        SimOptions o,
        Random rng)
    {
        var baseCal = profiles.FirstOrDefault(p => p.ProfileKey == CalibrationProfile.BoxBProfileKey)
                      ?? profiles.FirstOrDefault(p => p.ProfileKey == CalibrationProfile.DefaultProfileKey)
                      ?? profiles[0];

        var keys = profiles.Select(p => p.ProfileKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (keys.Length == 0) keys = [CalibrationProfile.BoxBProfileKey, CalibrationProfile.BoxAProfileKey];

        var plans = new List<ModelPlan>(models.Count);

        for (int i = 0; i < models.Count; i++)
        {
            var model = models[i];
            var eras = new SpecSnapshot[3];
            for (int era = 0; era < eras.Length; era++)
                eras[era] = BuildEraSnapshot(model, baseCal, era);

            var json = new Dictionary<(int, string), string>();
            for (int era = 0; era < eras.Length; era++)
            {
                foreach (string key in keys)
                {
                    var clone = SpecSnapshot.TryParse(eras[era].ToJson());
                    if (clone == null) continue;
                    clone.CalibrationProfile = key;
                    json[(era, key)] = clone.ToJson();
                }
            }

            plans.Add(new ModelPlan
            {
                Model = model,
                Eras = eras,
                Json = json,
                ProfileKeys = keys,
                NgFactor = 0.85 + rng.NextDouble() * 0.40 + (i == 0 ? 0.12 : 0),
                DriftQ = -(0.008 + rng.NextDouble() * 0.020),
                DriftEta = -(0.004 + rng.NextDouble() * 0.014),
                EpisodeStart = (int)(o.Days * (0.48 + i * 0.11)),
                EpisodeDays = 5 + rng.Next(3)
            });
        }

        return plans;
    }

    /// <summary>
    /// 三个规格版本：0=原始限值；1=效率上限收紧 2 个点、P2 上限收紧 4.5%；
    /// 2=效率上限回调 1 个点、真空上限放宽 5 kPa。版本切换点由 SnapshotKey 自然分组。
    /// </summary>
    private static SpecSnapshot BuildEraSnapshot(VacuumModelSetting model, CalibrationProfile cal, int era)
    {
        var snapshot = SpecSnapshot.From(model, cal, "Measured");
        snapshot.Steps = "Open,Eta1,Eta2,Eta3,Vac";

        if (era >= 1)
        {
            snapshot.EtaHi = Math.Max(snapshot.EtaLo + 1, Math.Round(snapshot.EtaHi - 2, 1));
            snapshot.P2Hi = Math.Round(snapshot.P2Hi * 0.955, 1);
        }

        if (era >= 2)
        {
            snapshot.EtaHi = Math.Round(snapshot.EtaHi + 1, 1);
            snapshot.VacuumHi = Math.Round(snapshot.VacuumHi + 5, 1);
        }

        return snapshot;
    }

    private static string PickProfile(ModelPlan plan, Random rng)
    {
        if (plan.ProfileKeys.Length == 1) return plan.ProfileKeys[0];
        double dice = rng.NextDouble();
        if (dice < 0.84) return plan.ProfileKeys[0];
        return plan.ProfileKeys[1 + rng.Next(plan.ProfileKeys.Length - 1)];
    }

    // ── 单条记录 ─────────────────────────────────────────────────────────

    private readonly record struct EnvironmentSample(double TempC, double HumidityRh, double PressureKpa);

    private static EnvironmentSample SampleEnvironment(Random rng, int dayIndex, DateTime time)
    {
        double seasonal = Math.Sin(2 * Math.PI * (dayIndex + 40) / 365.0);
        double daily = Math.Sin(2 * Math.PI * (time.Hour - 14) / 24.0);
        double temp = 22.0 + 3.2 * seasonal + 1.1 * daily + Gaussian(rng) * 0.55;
        double humi = 52.0 + 6.0 * Math.Sin(2 * Math.PI * (dayIndex + 90) / 365.0) + Gaussian(rng) * 2.0;
        double press = 101.3 + 0.22 * Math.Sin(2 * Math.PI * dayIndex / 11.0) + Gaussian(rng) * 0.05;

        return new EnvironmentSample(
            Math.Round(temp, 1),
            Math.Round(Math.Clamp(humi, 28, 75), 1),
            Math.Round(press, 2));
    }

    private TestRecord BuildRecord(
        ModelPlan plan,
        SpecSnapshot snapshot,
        int era,
        string profileKey,
        DateTime time,
        Random rng,
        bool legacy,
        string sn,
        double driftQ,
        double driftEta,
        double etaShift,
        EnvironmentSample env,
        bool forceNg,
        string[] pattern)
    {
        var model = plan.Model;

        double qw = Width(snapshot.QLo, snapshot.QHi);
        double pw = Width(snapshot.OpenPowerLo, snapshot.OpenPowerHi);
        double cw = Width(snapshot.OpenCurrentLo, snapshot.OpenCurrentHi);
        double p2w = Width(snapshot.P2Lo, snapshot.P2Hi);
        double ew = Width(snapshot.EtaLo, snapshot.EtaHi);
        double vw = Width(snapshot.VacuumLo, snapshot.VacuumHi);

        double q = snapshot.QLo + qw * 0.60 + driftQ * qw + Gaussian(rng) * qw * 0.085;
        double power = snapshot.OpenPowerLo + pw * 0.55 + Gaussian(rng) * pw * 0.085;
        double current = snapshot.OpenCurrentLo + cw * 0.45 + Gaussian(rng) * cw * 0.105;
        double p2 = snapshot.P2Lo + p2w * 0.62 + Gaussian(rng) * p2w * 0.090;
        double eta = snapshot.EtaLo + ew * 0.60 + driftEta * ew + etaShift * ew * 0.11
                     + Gaussian(rng) * ew * 0.110;
        double vacuum = snapshot.VacuumLo + vw * 0.55 + Gaussian(rng) * vw * 0.090;

        // 环境弱相关：温度升高使流量略降、湿度升高使效率略降（用于环境相关性面板）
        q *= 1.0 + (-0.010 * (env.TempC - 22.0));
        eta += -0.25 * (env.HumidityRh - 52.0);

        // 不同标定档给一点系统性偏差，让「标定档对比」出现可解释的均值差
        bool secondProfile = !profileKey.Equals(plan.ProfileKeys[0], StringComparison.OrdinalIgnoreCase);
        if (secondProfile)
        {
            p2 *= 1.012;
            eta -= 0.20;
        }

        q = ClampInside(q, snapshot.QLo, snapshot.QHi);
        power = ClampInside(power, snapshot.OpenPowerLo, snapshot.OpenPowerHi);
        current = ClampInside(current, snapshot.OpenCurrentLo, snapshot.OpenCurrentHi);
        p2 = ClampInside(p2, snapshot.P2Lo, snapshot.P2Hi);
        eta = ClampInside(eta, snapshot.EtaLo, snapshot.EtaHi);
        vacuum = ClampInside(vacuum, snapshot.VacuumLo, snapshot.VacuumHi);

        if (forceNg)
        {
            foreach (string key in pattern)
            {
                switch (key)
                {
                    case "Q": q = OutOfRange(rng, snapshot.QLo, snapshot.QHi); break;
                    case "OpenPower": power = OutOfRange(rng, snapshot.OpenPowerLo, snapshot.OpenPowerHi); break;
                    case "OpenCurrent": current = OutOfRange(rng, snapshot.OpenCurrentLo, snapshot.OpenCurrentHi); break;
                    case "P2": p2 = OutOfRange(rng, snapshot.P2Lo, snapshot.P2Hi); break;
                    case "Eta": eta = OutOfRange(rng, snapshot.EtaLo, snapshot.EtaHi); break;
                    case "Vacuum": vacuum = OutOfRange(rng, snapshot.VacuumLo, snapshot.VacuumHi); break;
                }
            }
        }

        bool ok = Within(q, snapshot.QLo, snapshot.QHi)
                  && Within(power, snapshot.OpenPowerLo, snapshot.OpenPowerHi)
                  && Within(current, snapshot.OpenCurrentLo, snapshot.OpenCurrentHi)
                  && Within(p2, snapshot.P2Lo, snapshot.P2Hi)
                  && Within(eta, snapshot.EtaLo, snapshot.EtaHi)
                  && Within(vacuum, snapshot.VacuumLo, snapshot.VacuumHi);

        string snapshotJson = legacy ? string.Empty : plan.Json[(era, profileKey)];

        return new TestRecord
        {
            RecId = NewRecId(time),
            Sn = sn,
            ModelName = model.ModelName,
            LineNum = model.LineNum,
            Unit = FlowUnitConverter.Label(model.FlowUnit),
            AddTime = time,
            TestQ = Math.Round(q, 2),
            TestOpenPower = Math.Round(power, 2),
            TestOpenCurrent = Math.Round(current, 2),
            TestP2 = Math.Round(p2, 2),
            TestP22 = Math.Round(p2 * (0.97 + rng.NextDouble() * 0.06), 2),
            TestP3 = Math.Round(p2 * (0.97 + rng.NextDouble() * 0.06), 2),
            TestEta = Math.Round(eta, 2),
            TestEta2 = Math.Round(eta * (0.97 + rng.NextDouble() * 0.06), 2),
            TestEta3 = Math.Round(eta * (0.97 + rng.NextDouble() * 0.06), 2),
            TestPow1 = Math.Round(power, 2),
            TestPow2 = Math.Round(power * (0.94 + rng.NextDouble() * 0.04), 2),
            TestPow3 = Math.Round(power * (0.92 + rng.NextDouble() * 0.04), 2),
            TestCur1 = Math.Round(current, 2),
            TestCur2 = Math.Round(current * (0.94 + rng.NextDouble() * 0.04), 2),
            TestCur3 = Math.Round(current * (0.92 + rng.NextDouble() * 0.04), 2),
            TestQ1 = Math.Round(q * (0.97 + rng.NextDouble() * 0.06), 2),
            TestQ2 = Math.Round(q * (0.97 + rng.NextDouble() * 0.06), 2),
            TestQ3 = Math.Round(q * (0.97 + rng.NextDouble() * 0.06), 2),
            TestVacuum = Math.Round(vacuum, 2),
            TestVacuum1 = Math.Round(vacuum * (0.98 + rng.NextDouble() * 0.04), 2),
            TestVacuum2 = Math.Round(vacuum * (0.98 + rng.NextDouble() * 0.04), 2),
            TestVacuum3 = Math.Round(vacuum * (0.98 + rng.NextDouble() * 0.04), 2),
            Rpm = (int)Math.Round(2900 + Gaussian(rng) * 60),
            ExportP = Math.Round(p2, 2),
            ExportEfficiencyPct = Math.Round(eta, 2),
            ExportEta = Math.Round(eta, 2).ToString("0.##", CultureInfo.InvariantCulture),
            TestValue = ok ? "OK" : "NG",
            EnvTempC = env.TempC,
            EnvHumiRh = env.HumidityRh,
            EnvPressureKpa = env.PressureKpa,
            SpecSnapshotJson = snapshotJson
        };
    }

    // ── 设备事件 ─────────────────────────────────────────────────────────

    private static readonly (string Device, string Kind, string Message)[] EventTemplates =
    [
        ("TempHumi", "Alarm", "环境温度超出 18-28℃ 允许范围"),
        ("TempHumi", "Alarm", "环境湿度高于 70%RH，注意结露风险"),
        ("Pressure", "Alarm", "气源压力低于 0.45MPa"),
        ("Pressure", "Alarm", "气源压力波动超限"),
        ("Electric", "Alarm", "相序保护动作，输出已断开"),
        ("Io", "Alarm", "急停按钮被触发"),
        ("Io", "Alarm", "扫码枪通讯中断"),
        ("Io", "Maintenance", "扫码枪镜面清洁完成"),
        ("Pressure", "Maintenance", "更换气源过滤器滤芯"),
        ("TempHumi", "Maintenance", "空调滤网清洗"),
        ("Io", "Info", "工装夹具换型完成"),
        ("Electric", "Info", "班前点检通过")
    ];

    private static Task AppendDayEventsAsync(List<DeviceEvent> buffer, DateTime day, Random rng, CancellationToken ct)
    {
        int count = day.DayOfWeek == DayOfWeek.Saturday ? 1 + rng.Next(2) : 2 + rng.Next(4);

        for (int i = 0; i < count; i++)
        {
            var template = EventTemplates[rng.Next(EventTemplates.Length)];
            var stamp = day.AddHours(8).AddSeconds(rng.Next(1, 20 * 3600));
            buffer.Add(new DeviceEvent
            {
                Timestamp = stamp,
                Device = template.Device,
                Kind = template.Kind,
                Message = EventMarker + template.Message
            });
        }

        return Task.CompletedTask;
    }

    // ── 数值工具 ─────────────────────────────────────────────────────────

    private string NewRecId(DateTime time)
        => time.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
           + (Interlocked.Increment(ref _recSeq) % 1000).ToString("000", CultureInfo.InvariantCulture);

    private static double Width(double lo, double hi)
        => hi > lo ? hi - lo : Math.Max(Math.Abs(hi) * 0.3, 1.0);

    private static bool Within(double value, double lo, double hi) => value >= lo && value <= hi;

    private static double ClampInside(double value, double lo, double hi)
    {
        double margin = Width(lo, hi) * 0.002;
        return Math.Clamp(value, lo + margin, hi - margin);
    }

    private static double OutOfRange(Random rng, double lo, double hi)
    {
        double width = Width(lo, hi);
        double delta = width * (0.008 + rng.NextDouble() * 0.035);
        bool canGoLow = lo > 0;
        bool below = canGoLow && rng.NextDouble() < 0.45;
        return below ? Math.Max(0, lo - delta) : hi + delta;
    }

    private static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
