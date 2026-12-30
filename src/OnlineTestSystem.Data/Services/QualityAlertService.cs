using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

using RecordWithItems = OnlineTestSystem.Data.Services.QualityRecordWithItems;
using static OnlineTestSystem.Data.Services.QualityAnalysisShared;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 主动质量预警：对一段区间内的测试记录做 SPC（X-MR 单值-移动极差）控制图判异，
/// 识别「单点越界 / 连续偏移 / 波动异常 / 不良突增」四类异常，并把结果落库供确认与处置。
///
/// 口径说明（与过程能力表保持一致，便于「控制图判异常 → Cpk 判能力」对照着看）：
/// · 控制线按「机型 + 规格版本 + 测量项」分别计算；改限值前后不共用一组控制线。
/// · 中心线取均值，σ 用移动极差估计（MRbar / d2，d2=1.128），与 Cpk 的组内 σ 同源。
/// · 判异取常用准则：单点越过 ±3σ、连续 7 点位于中心线同侧、移动极差越过 D4·MRbar、连续 3 台 NG。
/// · 同一机型/项目/类型的持续异常只保留一条记录（AlertKey 去重），确认或处置后再次复现才新开一条。
/// </summary>
public sealed class QualityAlertService
{
    /// <summary>移动极差法常数：MRbar / d2，d2(2) = 1.128。</summary>
    private const double MovingRangeConstant = 1.128;

    /// <summary>移动极差图的上控制限系数：D4(2) = 3.267。</summary>
    private const double MovingRangeD4 = 3.267;

    /// <summary>缺少有效规格快照的记录归入同一个版本组。</summary>
    private const string InvalidVersionKey = "__invalid__";

    private readonly IDbContextFactory<AppDbContext> _factory;

    public QualityAlertService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    // ── 扫描与落库 ─────────────────────────────────────────────────────────

    /// <summary>扫描区间内记录并更新预警。重复扫描是幂等的，不会产生重复记录。</summary>
    public async Task<QualityAlertScanResult> EvaluateAsync(
        QualityQuery query,
        AlertRuleSettings? settings = null,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var (created, updated) = await ScanCoreAsync(db, query, settings, ct);

        // 只有「用户主动扫描/预览」需要立刻回显列表；每台测试触发的自动扫描用
        // ScanAsync（不读最多 2000 条预警），见 ScanAsync 的注释。
        var alerts = await QueryAsync(db, new QualityAlertQuery(), ct);
        return new QualityAlertScanResult(created, updated, alerts.Count, alerts);
    }

    /// <summary>
    /// 只落库、不读列表：返回新开/刷新的条数。
    /// 自动扫描（每完成一台测试触发一次）只关心「有没有新增、要不要提示」，
    /// 而 <see cref="EvaluateAsync"/> 会再拉最多 2000 条预警回来，纯属白跑。
    /// </summary>
    public async Task<QualityAlertScanCounts> ScanAsync(
        QualityQuery query,
        AlertRuleSettings? settings = null,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var (created, updated) = await ScanCoreAsync(db, query, settings, ct);
        return new QualityAlertScanCounts(created, updated);
    }

    /// <summary>读记录 → 建控制线判异 → 持门闩落库。列表读取不在这里。</summary>
    private async Task<(int Created, int Updated)> ScanCoreAsync(
        AppDbContext db,
        QualityQuery query,
        AlertRuleSettings? settings,
        CancellationToken ct)
    {
        settings = Normalize(settings);

        // 读记录 + 算判异不持门闩：每完成一台测试都会扫一次，长区间要拉几万条记录、
        // 逐机型逐测量项建控制线，持闩期间操作员点「确认/处置预警」会一直转圈。
        // 门闩只保护「读现有预警 + SaveChanges」那一段（UpsertAsync 内部才读库写库），
        // 并发扫描最多重复算一遍，落库仍按 AlertKey 幂等。
        var records = await LoadRecordsAsync(db, query, ct);
        var candidates = BuildCandidates(records, settings);

        using (await DatabaseWriteGate.EnterQualityAlertsAsync(ct))
        {
            return await UpsertAsync(db, candidates, ct);
        }
    }

    /// <summary>构建某个机型 + 测量项的控制图，取该区间内最新规格版本的那一组记录。</summary>
    public async Task<SpcChart?> BuildChartAsync(
        string modelName,
        string itemKey,
        DateTime from,
        DateTime to,
        AlertRuleSettings? settings = null,
        CancellationToken ct = default)
    {
        settings = Normalize(settings);
        if (string.IsNullOrWhiteSpace(modelName) || string.IsNullOrWhiteSpace(itemKey)) return null;

        await using var db = await _factory.CreateDbContextAsync(ct);
        // 控制图只使用正式过程数据：模拟/演示数据与设备异常记录不得进入控制限或判异。
        var rows = FlattenFormal(
            await LoadRecordsAsync(db, new QualityQuery(from, to, modelName, null, QualityGroupBy.Day), ct));
        if (rows.Count == 0) return null;

        var ordered = rows.OrderBy(x => x.Record.AddTime).ToList();
        string latestVersion = ordered[^1].VersionKey;
        var versionRows = ordered.Where(x => x.VersionKey == latestVersion).ToList();

        var series = BuildSeries(versionRows, itemKey);
        if (series.Count < 2) return null;

        return BuildChart(modelName, itemKey, series, versionRows[0].Snapshot, settings);
    }

    // ── 查询与处置 ─────────────────────────────────────────────────────────

    public async Task<List<QualityAlert>> QueryAsync(QualityAlertQuery query, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await QueryAsync(db, query, ct);
    }

    private static async Task<List<QualityAlert>> QueryAsync(
        AppDbContext db,
        QualityAlertQuery query,
        CancellationToken ct)
    {
        IQueryable<QualityAlert> q = db.QualityAlerts.AsNoTracking();

        if (query.From.HasValue) q = q.Where(x => x.WindowEnd >= query.From.Value.Date);
        if (query.To.HasValue)
        {
            var to = query.To.Value.Date.AddDays(1);
            q = q.Where(x => x.WindowStart < to);
        }
        if (!string.IsNullOrWhiteSpace(query.ModelName)) q = q.Where(x => x.ModelName == query.ModelName);
        if (query.Status.HasValue) q = q.Where(x => x.Status == query.Status.Value);
        if (query.Severity.HasValue) q = q.Where(x => x.Severity == query.Severity.Value);

        return await q
            .OrderBy(x => x.Status)
            .ThenByDescending(x => x.Severity)
            .ThenByDescending(x => x.DetectedAt)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(query.MaxRows, 1, 2000))
            .ToListAsync(ct);
    }

    public async Task<QualityAlertSummary> GetSummaryAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.QualityAlerts.AsNoTracking()
            .Select(x => new { x.Status, x.Severity })
            .ToListAsync(ct);

        int openCritical = rows.Count(x => x.Status == QualityAlertStatus.Open && x.Severity == QualityAlertSeverity.Critical);
        int openWarning = rows.Count(x => x.Status == QualityAlertStatus.Open && x.Severity == QualityAlertSeverity.Warning);
        int acknowledged = rows.Count(x => x.Status == QualityAlertStatus.Acknowledged);
        return new QualityAlertSummary(openCritical, openWarning, acknowledged, rows.Count);
    }

    /// <summary>确认预警：已关注但异常仍在观察，不改变待办计数以外的判定结果。</summary>
    public Task<bool> AcknowledgeAsync(int id, string user, string? disposition, CancellationToken ct = default)
        => UpdateStatusAsync(id, QualityAlertStatus.Acknowledged, user, disposition, ct);

    /// <summary>处置闭环：异常已解决。再次复现会新开一条记录。</summary>
    public Task<bool> ResolveAsync(int id, string user, string? disposition, CancellationToken ct = default)
        => UpdateStatusAsync(id, QualityAlertStatus.Resolved, user, disposition, ct);

    private async Task<bool> UpdateStatusAsync(
        int id,
        QualityAlertStatus status,
        string user,
        string? disposition,
        CancellationToken ct)
    {
        using var alertWrite = await DatabaseWriteGate.EnterQualityAlertsAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var alert = await db.QualityAlerts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (alert == null) return false;

        string by = string.IsNullOrWhiteSpace(user) ? "unknown" : user.Trim();
        string note = (disposition ?? string.Empty).Trim();
        var now = DateTime.Now;

        alert.Status = status;
        if (!string.IsNullOrEmpty(note)) alert.Disposition = note;

        if (status == QualityAlertStatus.Resolved)
        {
            alert.ResolvedBy = by;
            alert.ResolvedAt = now;
            // 处置即视为已确认，避免同一条记录缺少确认信息
            if (string.IsNullOrEmpty(alert.AcknowledgedBy))
            {
                alert.AcknowledgedBy = by;
                alert.AcknowledgedAt ??= now;
            }
        }
        else
        {
            alert.AcknowledgedBy = by;
            alert.AcknowledgedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    // ── 判定 ───────────────────────────────────────────────────────────────

    private List<AlertCandidate> BuildCandidates(
        IReadOnlyList<TestRecord> records,
        AlertRuleSettings settings)
    {
        var candidates = new List<AlertCandidate>();

        // 模拟/演示数据与设备异常记录不参与正式 SPC 判异（NG 连发也只看正式过程数据）。
        // 每条记录只解析一次规格快照、只摊平一次实测项；后续 6 个测量项建序列时直接复用，
        // 不再对同一批记录反复反序列化 SpecSnapshotJson、反复重建 MeasuredItem。
        var formal = FlattenFormal(records);
        if (formal.Count == 0) return candidates;

        foreach (var modelGroup in formal
            .GroupBy(x => x.Record.ModelName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = modelGroup.OrderBy(x => x.Record.AddTime).ToList();

            // 同一区间内改过限值时，按规格版本分别建控制线，避免用一套控制线解释两批数据。
            foreach (var versionGroup in ordered.GroupBy(x => x.VersionKey).OrderBy(g => g.Min(r => r.Record.AddTime)))
            {
                var versionRecords = versionGroup.OrderBy(x => x.Record.AddTime).ToList();
                var snapshot = versionRecords[0].Snapshot;
                foreach (var itemKey in QualityStatisticsKeys.ItemOrder)
                {
                    var series = BuildSeries(versionRecords, itemKey);
                    if (series.Count < settings.MinSamples) continue;
                    candidates.AddRange(EvaluateSpc(modelGroup.Key, itemKey, series, snapshot, settings));
                }
            }

            var ng = EvaluateNgRun(modelGroup.Key, ordered.Select(x => x.Record).ToList(), settings);
            if (ng != null) candidates.Add(ng);
        }

        return candidates;
    }

    private static List<AlertCandidate> EvaluateSpc(
        string modelName,
        string itemKey,
        IReadOnlyList<(DateTime Time, double Value)> series,
        SpecSnapshot? snapshot,
        AlertRuleSettings settings)
    {
        var result = new List<AlertCandidate>();
        var stats = ComputeStats(series, settings);
        if (!stats.HasSigma) return result; // 过程无波动信息，无法判定

        string unit = UnitFor(itemKey, snapshot);
        var rules = ClassifyPoints(stats, settings);
        DateTime windowStart = series[0].Time;
        DateTime windowEnd = series[^1].Time;

        // R1：单点越过 ±3σ 控制限
        int beyondCount = 0, worstIndex = -1;
        double worstDeviation = 0;
        for (int i = 0; i < stats.N; i++)
        {
            if (!string.Equals(rules[i], QualityAlertRules.BeyondLimits, StringComparison.Ordinal)) continue;
            beyondCount++;
            double deviation = Math.Abs(stats.Values[i] - stats.Center);
            if (deviation > worstDeviation)
            {
                worstDeviation = deviation;
                worstIndex = i;
            }
        }
        if (beyondCount > 0 && worstIndex >= 0)
        {
            result.Add(new AlertCandidate(
                Kind: QualityAlertKind.BeyondLimits,
                Severity: QualityAlertSeverity.Critical,
                ModelName: modelName,
                ItemKey: itemKey,
                Unit: unit,
                RuleKey: QualityAlertRules.BeyondLimits,
                Value: stats.Values[worstIndex],
                CenterLine: stats.Center,
                Ucl: stats.Ucl,
                Lcl: stats.Lcl,
                SampleCount: stats.N,
                ViolationCount: beyondCount,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Message: string.Format(CultureInfo.InvariantCulture,
                    "{0} beyond {1:0.##} sigma: {2:0.###} (CL {3:0.###}, UCL {4:0.###}, LCL {5:0.###}); {6}/{7} point(s)",
                    itemKey, settings.SigmaLimit, stats.Values[worstIndex], stats.Center, stats.Ucl, stats.Lcl, beyondCount, stats.N)));
        }

        // R2：连续多点位于中心线同一侧（过程均值发生移动）
        var (runLength, runEndIndex) = LongestRun(stats.Values, stats.Center);
        if (runLength >= settings.RunLength && runEndIndex >= 0)
        {
            result.Add(new AlertCandidate(
                Kind: QualityAlertKind.ContinuousShift,
                Severity: QualityAlertSeverity.Warning,
                ModelName: modelName,
                ItemKey: itemKey,
                Unit: unit,
                RuleKey: QualityAlertRules.RunShift,
                Value: stats.Values[runEndIndex],
                CenterLine: stats.Center,
                Ucl: stats.Ucl,
                Lcl: stats.Lcl,
                SampleCount: stats.N,
                ViolationCount: runLength,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Message: string.Format(CultureInfo.InvariantCulture,
                    "{0}: {1} consecutive point(s) on one side of CL {2:0.###} (n={3})",
                    itemKey, runLength, stats.Center, stats.N)));
        }

        // R3：移动极差越过上控制限（过程波动变大）
        int mrViolations = 0;
        double maxMr = 0;
        foreach (double mr in stats.MovingRanges)
        {
            if (mr <= stats.MrUcl) continue;
            mrViolations++;
            if (mr > maxMr) maxMr = mr;
        }
        if (mrViolations > 0)
        {
            result.Add(new AlertCandidate(
                Kind: QualityAlertKind.VolatilitySpike,
                Severity: QualityAlertSeverity.Warning,
                ModelName: modelName,
                ItemKey: itemKey,
                Unit: unit,
                RuleKey: QualityAlertRules.MovingRange,
                Value: maxMr,
                CenterLine: stats.Center,
                Ucl: stats.Ucl,
                Lcl: stats.Lcl,
                SampleCount: stats.N,
                ViolationCount: mrViolations,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Message: string.Format(CultureInfo.InvariantCulture,
                    "{0}: moving range {1:0.###} over MR UCL {2:0.###} (MRbar {3:0.###}); {4} occurrence(s)",
                    itemKey, maxMr, stats.MrUcl, stats.MrBar, mrViolations)));
        }

        return result;
    }

    private static AlertCandidate? EvaluateNgRun(
        string modelName,
        IReadOnlyList<TestRecord> ordered,
        AlertRuleSettings settings)
    {
        int run = 0, runStart = -1;
        int bestRun = 0, bestStart = -1, bestEnd = -1;

        for (int i = 0; i < ordered.Count; i++)
        {
            if (!IsOk(ordered[i]))
            {
                if (run == 0) runStart = i;
                run++;
                if (run > bestRun)
                {
                    bestRun = run;
                    bestStart = runStart;
                    bestEnd = i;
                }
            }
            else
            {
                run = 0;
                runStart = -1;
            }
        }

        if (bestRun < settings.NgRunLength || bestStart < 0) return null;

        var endTime = ordered[bestEnd].AddTime;
        return new AlertCandidate(
            Kind: QualityAlertKind.NgSpike,
            Severity: QualityAlertSeverity.Critical,
            ModelName: modelName,
            ItemKey: string.Empty,
            Unit: string.Empty,
            RuleKey: QualityAlertRules.NgRun,
            Value: bestRun,
            CenterLine: null,
            Ucl: null,
            Lcl: null,
            SampleCount: ordered.Count,
            ViolationCount: bestRun,
            WindowStart: ordered[bestStart].AddTime,
            WindowEnd: endTime,
            Message: string.Format(CultureInfo.InvariantCulture,
                "{0} consecutive NG unit(s), last at {1:yyyy-MM-dd HH:mm}",
                bestRun, endTime));
    }

    // ── 控制图 ─────────────────────────────────────────────────────────────

    private static SpcChart BuildChart(
        string modelName,
        string itemKey,
        IReadOnlyList<(DateTime Time, double Value)> series,
        SpecSnapshot? snapshot,
        AlertRuleSettings settings)
    {
        var stats = ComputeStats(series, settings);
        var rules = stats.HasSigma ? ClassifyPoints(stats, settings) : new string[stats.N];

        var points = new List<SpcPoint>(stats.N);
        for (int i = 0; i < stats.N; i++)
            points.Add(new SpcPoint(i, series[i].Time, stats.Values[i], !string.IsNullOrEmpty(rules[i]), rules[i] ?? string.Empty));

        return new SpcChart(
            ModelName: modelName,
            ItemKey: itemKey,
            Unit: UnitFor(itemKey, snapshot),
            SampleCount: stats.N,
            CenterLine: stats.Center,
            Sigma: stats.Sigma,
            Ucl: stats.Ucl,
            Lcl: stats.Lcl,
            MrBar: stats.MrBar,
            MrUcl: stats.MrUcl,
            Points: points);
    }

    // ── 统计与判异 ─────────────────────────────────────────────────────────

    private sealed record SpcStats(
        int N,
        double Center,
        double MrBar,
        double Sigma,
        double Ucl,
        double Lcl,
        double MrUcl,
        double[] Values,
        double[] MovingRanges)
    {
        public bool HasSigma => Sigma > 1e-9;
    }

    private static SpcStats ComputeStats(
        IReadOnlyList<(DateTime Time, double Value)> series,
        AlertRuleSettings settings)
    {
        int n = series.Count;
        var values = new double[n];
        for (int i = 0; i < n; i++) values[i] = series[i].Value;

        double center = values.Average();

        var movingRanges = new double[Math.Max(0, n - 1)];
        double mrSum = 0;
        for (int i = 1; i < n; i++)
        {
            movingRanges[i - 1] = Math.Abs(values[i] - values[i - 1]);
            mrSum += movingRanges[i - 1];
        }

        double mrBar = movingRanges.Length > 0 ? mrSum / movingRanges.Length : 0;
        double sigma = mrBar > 0 ? mrBar / MovingRangeConstant : 0;

        return new SpcStats(
            N: n,
            Center: center,
            MrBar: mrBar,
            Sigma: sigma,
            Ucl: center + settings.SigmaLimit * sigma,
            Lcl: center - settings.SigmaLimit * sigma,
            MrUcl: MovingRangeD4 * mrBar,
            Values: values,
            MovingRanges: movingRanges);
    }

    /// <summary>逐点标注命中的判异规则（越界优先于连续偏移，连续偏移优先于移动极差）。</summary>
    private static string[] ClassifyPoints(SpcStats stats, AlertRuleSettings settings)
    {
        var rules = new string[stats.N];

        // 单点越界
        for (int i = 0; i < stats.N; i++)
            if (Math.Abs(stats.Values[i] - stats.Center) > settings.SigmaLimit * stats.Sigma)
                rules[i] = QualityAlertRules.BeyondLimits;

        // 连续同侧
        int run = 0, runStart = -1;
        for (int i = 0; i < stats.N; i++)
        {
            bool counted = stats.Values[i] > stats.Center || stats.Values[i] < stats.Center;
            if (!counted)
            {
                FlushRun(rules, runStart, run, settings);
                run = 0;
                runStart = -1;
                continue;
            }

            bool continues = run > 0 && (stats.Values[i] > stats.Center) == (stats.Values[i - 1] > stats.Center);
            if (continues)
            {
                run++;
            }
            else
            {
                FlushRun(rules, runStart, run, settings);
                run = 1;
                runStart = i;
            }
        }
        FlushRun(rules, runStart, run, settings);

        // 移动极差越界
        for (int i = 1; i < stats.N; i++)
            if (stats.MovingRanges[i - 1] > stats.MrUcl && string.IsNullOrEmpty(rules[i]))
                rules[i] = QualityAlertRules.MovingRange;

        return rules;
    }

    private static void FlushRun(string[] rules, int start, int length, AlertRuleSettings settings)
    {
        if (length < settings.RunLength || start < 0) return;
        for (int k = start; k < start + length; k++)
            if (string.IsNullOrEmpty(rules[k])) rules[k] = QualityAlertRules.RunShift;
    }

    private static (int Length, int EndIndex) LongestRun(IReadOnlyList<double> values, double center)
    {
        int bestLength = 0, bestEnd = -1, run = 0, end = -1;
        for (int i = 0; i < values.Count; i++)
        {
            bool counted = values[i] > center || values[i] < center;
            if (!counted)
            {
                run = 0;
                end = -1;
                continue;
            }

            run = run > 0 && (values[i] > center) == (values[end] > center) ? run + 1 : 1;
            end = i;
            if (run > bestLength)
            {
                bestLength = run;
                bestEnd = i;
            }
        }
        return (bestLength, bestEnd);
    }

    // ── 落库 ───────────────────────────────────────────────────────────────

    private static async Task<(int Created, int Updated)> UpsertAsync(
        AppDbContext db,
        IReadOnlyList<AlertCandidate> candidates,
        CancellationToken ct)
    {
        int created = 0, updated = 0;
        var now = DateTime.Now;

        var latestByKey = candidates
            .GroupBy(c => $"{c.Kind}|{c.ModelName}|{c.ItemKey}", StringComparer.Ordinal)
            .Select(g => g.OrderBy(x => x.WindowEnd).ThenBy(x => x.ViolationCount).Last())
            .ToList();

        foreach (var c in latestByKey)
        {
            string key = $"{c.Kind}|{c.ModelName}|{c.ItemKey}";
            string recurrenceKey = $"{key}#{c.WindowEnd:yyyyMMddHHmmssfff}";
            // 机型名里可能含 '_'（LIKE 通配符），EF Core 翻译 StartsWith 时会转义 %/_，
            // 所以这里不会跨机型误匹配（有测试盯着：Scan_DoesNotMergeAlertsAcrossModels…）。
            var matching = await db.QualityAlerts
                .Where(x => x.AlertKey == key || x.AlertKey.StartsWith(key + "#"))
                .OrderByDescending(x => x.DetectedAt)
                .ThenByDescending(x => x.Id)
                .ToListAsync(ct);
            var existing = matching.FirstOrDefault(x => x.Status != QualityAlertStatus.Resolved)
                           ?? matching.FirstOrDefault();

            if (existing == null)
            {
                db.QualityAlerts.Add(NewEntity(c, key, now));
                created++;
                continue;
            }

            if (existing.Status != QualityAlertStatus.Resolved)
            {
                // 异常仍在持续：刷新最新判定，保留已有的确认/处置信息
                ApplyCandidate(existing, c, now, keepStatus: true);
                updated++;
                continue;
            }

            // 已闭环：只有异常出现在处置之后才算复现，新开一条
            if (c.WindowEnd > (existing.ResolvedAt ?? existing.LastSeenAt)
                && matching.All(x => x.AlertKey != recurrenceKey))
            {
                db.QualityAlerts.Add(NewEntity(c, recurrenceKey, now));
                created++;
            }
        }

        if (created + updated > 0) await db.SaveChangesAsync(ct);
        return (created, updated);
    }

    private static QualityAlert NewEntity(AlertCandidate c, string key, DateTime now)
    {
        var entity = new QualityAlert { AlertKey = key, DetectedAt = now };
        ApplyCandidate(entity, c, now, keepStatus: false);
        return entity;
    }

    private static void ApplyCandidate(QualityAlert entity, AlertCandidate c, DateTime now, bool keepStatus)
    {
        entity.Kind = c.Kind;
        entity.Severity = c.Severity;
        if (!keepStatus) entity.Status = QualityAlertStatus.Open;
        entity.ModelName = c.ModelName;
        entity.ItemKey = c.ItemKey;
        entity.Unit = c.Unit;
        entity.RuleKey = c.RuleKey;
        entity.LastSeenAt = now;
        entity.WindowStart = c.WindowStart;
        entity.WindowEnd = c.WindowEnd;
        entity.SampleCount = c.SampleCount;
        entity.ViolationCount = c.ViolationCount;
        entity.CenterLine = c.CenterLine;
        entity.Ucl = c.Ucl;
        entity.Lcl = c.Lcl;
        entity.Value = c.Value;
        entity.Message = c.Message;
    }

    // ── 辅助 ───────────────────────────────────────────────────────────────

    private static async Task<List<TestRecord>> LoadRecordsAsync(
        AppDbContext db,
        QualityQuery query,
        CancellationToken ct)
    {
        return await FilterRecordsInRange(db.TestRecords.AsNoTracking(), query)
            .OrderBy(x => x.AddTime)
            .ToListAsync(ct);
    }

    /// <summary>
    /// 一条记录 + 已解析的规格快照 + 已摊平的实测项。SPC 判异时需要按 6 个测量项分别建序列，
    /// 逐项重新解析快照/重建测量项既慢又浪费，所以记录进入判异前统一先摊平一次。
    /// </summary>
    private sealed record FlattenedRecord(
        RecordWithItems Row,
        SpecSnapshot? Snapshot,
        string VersionKey)
    {
        public TestRecord Record => Row.Record;
        public IReadOnlyDictionary<string, MeasuredItem> Items => Row.Items;
    }

    /// <summary>只保留正式过程数据（模拟/设备异常记录不参与控制限与判异），并逐条摊平一次。</summary>
    private static List<FlattenedRecord> FlattenFormal(IReadOnlyList<TestRecord> records)
    {
        var result = new List<FlattenedRecord>(records.Count);
        foreach (var record in records)
        {
            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            if (QualityRecordData.ClassifyProcessData(record, snapshot) != QualityFormalExclusion.None) continue;
            result.Add(new FlattenedRecord(
                new RecordWithItems(record, BuildItemMap(record, snapshot)),
                snapshot,
                VersionKey(snapshot)));
        }
        return result;
    }

    private static List<(DateTime Time, double Value)> BuildSeries(
        IReadOnlyList<FlattenedRecord> records,
        string itemKey)
    {
        var series = new List<(DateTime, double)>(records.Count);
        foreach (var record in records)
        {
            if (!record.Items.TryGetValue(itemKey, out var item)) continue;
            series.Add((record.Record.AddTime, item.Value));
        }
        return series;
    }

    private static string VersionKey(SpecSnapshot? snapshot)
        => snapshot == null ? InvalidVersionKey : QualityStatisticsService.SnapshotKey(snapshot);

    private static string UnitFor(string itemKey, SpecSnapshot? snapshot) => itemKey switch
    {
        QualityStatisticsKeys.ItemFlow => snapshot?.FlowUnit ?? "L/s",
        QualityStatisticsKeys.ItemPower or QualityStatisticsKeys.ItemP2 => "W",
        QualityStatisticsKeys.ItemCurrent => "A",
        QualityStatisticsKeys.ItemEfficiency => "%",
        QualityStatisticsKeys.ItemVacuum => snapshot != null
            ? TestStandardCatalog.VacuumUnitLabel(TestStandardCatalog.Parse(snapshot.Standard))
            : "kPa",
        _ => string.Empty
    };

    private static AlertRuleSettings Normalize(AlertRuleSettings? settings)
    {
        settings ??= AlertRuleSettings.Default;
        return settings with
        {
            MinSamples = Math.Clamp(settings.MinSamples, 4, 200),
            SigmaLimit = settings.SigmaLimit is > 0 and <= 6 ? settings.SigmaLimit : 3.0,
            RunLength = Math.Clamp(settings.RunLength, 4, 20),
            NgRunLength = Math.Clamp(settings.NgRunLength, 2, 20)
        };
    }

    private sealed record AlertCandidate(
        QualityAlertKind Kind,
        QualityAlertSeverity Severity,
        string ModelName,
        string ItemKey,
        string Unit,
        string RuleKey,
        double? Value,
        double? CenterLine,
        double? Ucl,
        double? Lcl,
        int SampleCount,
        int ViolationCount,
        DateTime WindowStart,
        DateTime WindowEnd,
        string Message);
}
