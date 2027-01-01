using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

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
/// · 扫描使用轻量投影与增量窗口状态：正常新增一台只读取该条记录并更新受影响窗口，
///   状态失效（跨天/补存/删除归档/乱序/规则或缓存异常）时自动回退到全量重建。
/// </summary>
public class QualityAlertService
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly SpcStateStore? _configuredStateStore;
    private readonly object _analyzerGate = new();
    private SpcIncrementalAnalyzer? _analyzer;

    public QualityAlertService(IDbContextFactory<AppDbContext> factory)
        : this(factory, stateStore: null)
    {
    }

    public QualityAlertService(IDbContextFactory<AppDbContext> factory, SpcStateStore? stateStore)
    {
        _factory = factory;
        _configuredStateStore = stateStore;
    }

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

    /// <summary>读投影/更新增量窗口/判异 → 持门闩落库。列表读取不在这里。</summary>
    private async Task<(int Created, int Updated)> ScanCoreAsync(
        AppDbContext db,
        QualityQuery query,
        AlertRuleSettings? settings,
        CancellationToken ct)
    {
        settings = SpcIncrementalAnalyzer.Normalize(settings);

        // 读投影 + 增量合并 + 判异不持门闩：每完成一台测试都会扫一次，
        // 持闩期间操作员点「确认/处置预警」会一直转圈。门闩只保护落库那一段。
        var analyzer = GetAnalyzer(db);
        var outcome = await analyzer.AnalyzeAsync(db, query, settings, ct);

        using (await DatabaseWriteGate.EnterQualityAlertsAsync(ct))
        {
            return await UpsertAsync(db, outcome.Candidates, ct);
        }
    }

    private SpcIncrementalAnalyzer GetAnalyzer(AppDbContext db)
    {
        var analyzer = _analyzer;
        if (analyzer != null) return analyzer;

        lock (_analyzerGate)
        {
            if (_analyzer != null) return _analyzer;
            var store = _configuredStateStore ?? new SpcStateStore(ResolveStateDirectory(db));
            _analyzer = new SpcIncrementalAnalyzer(_factory, store);
            return _analyzer;
        }
    }

    private static string? ResolveStateDirectory(AppDbContext db)
    {
        try
        {
            string? dataSource = db.Database.GetDbConnection().DataSource;
            if (string.IsNullOrWhiteSpace(dataSource)
                || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase))
                return null;

            string full = Path.GetFullPath(dataSource);
            string? directory = Path.GetDirectoryName(full);
            return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, ".spc-state");
        }
        catch (Exception)
        {
            // 无法获取数据库路径时退化为仅内存缓存，仍可通过重建保证正确性。
            return null;
        }
    }

    /// <summary>构建某个机型 + 测量项的控制图，取该区间内最新规格版本的那一组记录。</summary>
    public virtual async Task<SpcChart?> BuildChartAsync(
        string modelName,
        string itemKey,
        DateTime from,
        DateTime to,
        AlertRuleSettings? settings = null,
        CancellationToken ct = default)
    {
        settings = SpcIncrementalAnalyzer.Normalize(settings);
        if (string.IsNullOrWhiteSpace(modelName) || string.IsNullOrWhiteSpace(itemKey)) return null;

        await using var db = await _factory.CreateDbContextAsync(ct);
        // 控制图只使用正式过程数据：模拟/演示数据与设备异常记录不得进入控制限或判异。
        var rebuilder = new SpcRebuildService(_factory);
        var projections = await rebuilder.LoadProjectionsAsync(
            db, new QualityQuery(from, to, modelName, null, QualityGroupBy.Day), ct);
        var formal = projections
            .Where(x => x.IsFormal)
            .OrderBy(x => x.AddTime)
            .ThenBy(x => x.RecId, StringComparer.Ordinal)
            .ToList();
        if (formal.Count == 0) return null;

        string latestVersion = formal[^1].SpecVersionKey;
        var versionRows = formal.Where(x => x.SpecVersionKey == latestVersion).ToList();

        var series = SpcIncrementalAnalyzer.BuildSeries(versionRows, itemKey);
        if (series.Count < 2) return null;

        return BuildChart(modelName, itemKey, series, versionRows[0], settings);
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
        return await Filter(db.QualityAlerts.AsNoTracking(), query)
            .OrderBy(x => x.Status)
            .ThenByDescending(x => x.Severity)
            .ThenByDescending(x => x.DetectedAt)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(query.MaxRows, 1, 2000))
            .ToListAsync(ct);
    }

    private static IQueryable<QualityAlert> Filter(IQueryable<QualityAlert> q, QualityAlertQuery? query)
    {
        if (query == null) return q;

        if (query.From.HasValue) q = q.Where(x => x.WindowEnd >= query.From.Value.Date);
        if (query.To.HasValue)
        {
            var to = query.To.Value.Date.AddDays(1);
            q = q.Where(x => x.WindowStart < to);
        }
        if (!string.IsNullOrWhiteSpace(query.ModelName)) q = q.Where(x => x.ModelName == query.ModelName);
        if (query.Status.HasValue) q = q.Where(x => x.Status == query.Status.Value);
        if (query.Severity.HasValue) q = q.Where(x => x.Severity == query.Severity.Value);
        return q;
    }

    /// <summary>全库预警概览计数（不限机型与时间段）。</summary>
    public Task<QualityAlertSummary> GetSummaryAsync(CancellationToken ct = default)
        => GetSummaryAsync(filter: null, ct);

    /// <summary>
    /// 按查询条件统计预警概览（与列表同一筛选口径，MaxRows 不参与计数）。
    /// 质量页角标、页签计数与汇总文案应与当前列表使用同一范围，避免跨范围统计。
    /// </summary>
    public async Task<QualityAlertSummary> GetSummaryAsync(QualityAlertQuery? filter, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await Filter(db.QualityAlerts.AsNoTracking(), filter)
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

    // ── 控制图 ─────────────────────────────────────────────────────────────

    private static SpcChart BuildChart(
        string modelName,
        string itemKey,
        IReadOnlyList<(DateTime Time, double Value)> series,
        SpcRecordProjection sample,
        AlertRuleSettings settings)
    {
        var stats = SpcIncrementalAnalyzer.ComputeStats(series, settings);
        var rules = stats.HasSigma
            ? SpcIncrementalAnalyzer.ClassifyPoints(stats, settings)
            : new string[stats.N];

        var points = new List<SpcPoint>(stats.N);
        for (int i = 0; i < stats.N; i++)
            points.Add(new SpcPoint(i, series[i].Time, stats.Values[i], !string.IsNullOrEmpty(rules[i]), rules[i] ?? string.Empty));

        return new SpcChart(
            ModelName: modelName,
            ItemKey: itemKey,
            Unit: SpcIncrementalAnalyzer.UnitFor(itemKey, sample),
            SampleCount: stats.N,
            CenterLine: stats.Center,
            Sigma: stats.Sigma,
            Ucl: stats.Ucl,
            Lcl: stats.Lcl,
            MrBar: stats.MrBar,
            MrUcl: stats.MrUcl,
            Points: points);
    }

    // ── 落库 ───────────────────────────────────────────────────────────────

    private static async Task<(int Created, int Updated)> UpsertAsync(
        AppDbContext db,
        IReadOnlyList<SpcAlertCandidate> candidates,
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

    private static QualityAlert NewEntity(SpcAlertCandidate c, string key, DateTime now)
    {
        var entity = new QualityAlert { AlertKey = key, DetectedAt = now };
        ApplyCandidate(entity, c, now, keepStatus: false);
        return entity;
    }

    private static void ApplyCandidate(QualityAlert entity, SpcAlertCandidate c, DateTime now, bool keepStatus)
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
}
