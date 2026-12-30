using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public enum HistoryQueryType
{
    All,
    ByRecId,
    BySn,
    ByModelName,
    ByTimeRange
}

/// <summary>
/// 历史记录查询条件。ToExclusive 使用半开区间；普通历史页仍由日期控件转换成整天边界，
/// 质量统计下钻可保留小时、班次和预警窗口的精确时间。
/// </summary>
public sealed record HistoryRecordQuery(
    HistoryQueryType QueryType = HistoryQueryType.All,
    string? Keyword = null,
    DateTime? FromInclusive = null,
    DateTime? ToExclusive = null,
    string? ModelName = null,
    int? LineNum = null,
    string? Result = null,
    string? ItemKey = null,
    bool ItemMustBeNg = false,
    string? SpecVersionKey = null,

    string? Standard = null,

    /// <summary>精确记录号（SPC 异常点下钻）；为空时不过滤。</summary>
    string? RecId = null);

/// <summary>一次历史分页查询的记录与全量计数。</summary>
public sealed record HistoryRecordPage(
    List<TestRecord> Records,
    int TotalCount,
    int OkCount,
    int NgCount);

/// <summary>
/// 详情抽屉一次取回的数据：同 SN 复测链、当前运行原始数据、对比运行原始数据。
/// 三项在同一 DbContext 中顺序查询，避免详情加载反复新建上下文/连接。
/// </summary>
public sealed record HistoryDetailBundle(
    List<TestRecord> SameSnRecords,
    TestRunData? RunData,
    TestRunData? ComparisonRunData);

public sealed class OnlineTestRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public OnlineTestRepository(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<bool> VerifyPasswordAsync(string password, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.Passwords.ToListAsync(ct);
        foreach (var row in rows)
        {
            if (OnlineTestSystem.Core.Services.PasswordHasher.Verify(password, row.PasswordValue))
            {
                if (!OnlineTestSystem.Core.Services.PasswordHasher.IsHashed(row.PasswordValue))
                {
                    row.PasswordValue = OnlineTestSystem.Core.Services.PasswordHasher.Hash(password);
                    row.UpdatedAt = DateTime.Now;
                    await db.SaveChangesAsync(ct);
                }
                return true;
            }
        }
        return false;
    }

    public async Task<bool> ChangePasswordAsync(string oldPassword, string newPassword, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.Passwords.ToListAsync(ct);
        var entity = rows.FirstOrDefault(x => OnlineTestSystem.Core.Services.PasswordHasher.Verify(oldPassword, x.PasswordValue));
        if (entity == null) return false;

        entity.PasswordValue = OnlineTestSystem.Core.Services.PasswordHasher.Hash(newPassword);
        entity.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<List<VacuumModelSetting>> GetAllModelsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var models = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        foreach (var m in models) m.EnsureStepLimits();
        return models;
    }

    public async Task<VacuumModelSetting> GetActiveModelAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var settings = await db.RuntimeSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings != null && !string.IsNullOrWhiteSpace(settings.ActiveModelName))
        {
            var found = await db.VacuumSettings.AsNoTracking()
                .Include(x => x.StepLimits)
                .FirstOrDefaultAsync(x => x.ModelName == settings.ActiveModelName, ct);
            if (found == null)
                throw new OnlineTestSystem.Core.Services.TestConfigurationException(
                    ConfigErrorCodes.ActiveModelMissing,
                    $"The configured active model '{settings.ActiveModelName}' does not exist.",
                    settings.ActiveModelName);
            found.EnsureStepLimits();
            return found;
        }
        var fallback = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .FirstOrDefaultAsync(ct) ?? new VacuumModelSetting();
        fallback.EnsureStepLimits();
        return fallback;
    }

    /// <summary>按机型名取参数；用于历史记录报告在缺少快照时回退到同名机型限值。</summary>
    public async Task<VacuumModelSetting?> GetModelByNameAsync(string modelName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return null;
        string normalized = modelName.Trim().ToUpperInvariant();
        await using var db = await _factory.CreateDbContextAsync(ct);
        var model = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .FirstOrDefaultAsync(x => x.ModelName.ToUpper() == normalized, ct);
        model?.EnsureStepLimits();
        return model;
    }

    public async Task SaveOrUpdateModelAsync(VacuumModelSetting model, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyModelAsync(db, model, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// 配方保存只写机型与审计，不改变当前生产机型。
    /// 当前机型切换必须显式调用 <see cref="ActivateModelWithAuditAsync"/>。
    /// 条码开关随配方走，因此不再单独写 shift_statistics。
    /// </summary>
    public async Task SaveModelConfigurationAsync(
        VacuumModelSetting model,
        IReadOnlyList<AuditEntry>? audits,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyModelAsync(db, model, ct);
        await AttachAuditsAsync(db, audits, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>显式切换当前生产机型；只写 ActiveModelName，不重写配方或工位设置。</summary>
    public async Task ActivateModelWithAuditAsync(
        string modelName,
        AuditEntry? audit,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        bool modelExists = await db.VacuumSettings.AnyAsync(x => x.ModelName == modelName, ct);
        if (!modelExists)
            throw new OnlineTestSystem.Core.Services.TestConfigurationException(
                $"The selected model '{modelName}' does not exist.");

        var runtime = await db.RuntimeSettings.FirstOrDefaultAsync(ct);
        if (runtime == null)
        {
            runtime = new AppRuntimeSettings { ActiveModelName = modelName };
            db.RuntimeSettings.Add(runtime);
        }
        else
        {
            runtime.ActiveModelName = modelName;
        }

        if (audit != null) await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteModelAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        bool deleted = await ApplyDeleteModelAsync(db, id, ct);
        if (deleted) await db.SaveChangesAsync(ct);
        return deleted;
    }

    /// <summary>删除机型与对应审计同事务提交。</summary>
    public async Task<bool> DeleteModelWithAuditAsync(int id, AuditEntry? audit, CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        bool deleted = await ApplyDeleteModelAsync(db, id, ct);
        if (!deleted) return false;

        if (audit != null) await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<(CalibrationProfile Amend3a, CalibrationProfile Amend3b)> GetCalibrationProfilesAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var a = await db.CalibrationProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileKey == "Amend3a", ct);
        var b = await db.CalibrationProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileKey == "Amend3b", ct);
        if (a == null || b == null)
            throw new OnlineTestSystem.Core.Services.TestConfigurationException(
                ConfigErrorCodes.CalibrationProfilesMissing,
                "Both Amend3a and Amend3b calibration profiles must be configured.");
        return (a, b);
    }

    public async Task SaveCalibrationProfileAsync(CalibrationProfile profile, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyCalibrationAsync(db, profile, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>校准系数与对应审计同事务提交。</summary>
    public async Task SaveCalibrationWithAuditAsync(
        CalibrationProfile profile,
        AuditEntry? audit,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyCalibrationAsync(db, profile, ct);
        if (audit != null) await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AppRuntimeSettings> GetRuntimeSettingsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.RuntimeSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AppRuntimeSettings();
    }

    public async Task SaveRuntimeSettingsAsync(AppRuntimeSettings settings, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyRuntimeSettingsAsync(db, settings, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>运行时设置与对应审计同事务提交（设备运维/维护参数保存）。</summary>
    public async Task SaveRuntimeSettingsWithAuditAsync(
        AppRuntimeSettings settings,
        AuditEntry? audit,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyRuntimeSettingsAsync(db, settings, ct);
        if (audit != null) await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
    }

    private static async Task ApplyModelAsync(AppDbContext db, VacuumModelSetting model, CancellationToken ct)
    {
        string normalized = model.ModelName.Trim().ToUpperInvariant();
        // 必须 Include 分步限值：否则 EnsureStepLimits 看不到已有行，
        // 会再插 5 行同 (ModelId, Step) 的记录，撞唯一索引。
        var existing = await db.VacuumSettings
            .Include(x => x.StepLimits)
            .FirstOrDefaultAsync(x => x.ModelName.ToUpper() == normalized, ct);
        if (existing == null)
        {
            model.AddTime = DateTime.Now;
            model.EnsureStepLimits();
            db.VacuumSettings.Add(model);
            return;
        }

        // 逐字段复制与分步限值 upsert 统一在实体里维护，
        // 避免这段逻辑与配置包导入各抄一份后再也同步不上。
        existing.CopyValuesFrom(model);
    }

    private static async Task<bool> ApplyDeleteModelAsync(AppDbContext db, int id, CancellationToken ct)
    {
        var item = await db.VacuumSettings.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (item == null) return false;
        if (!await db.VacuumSettings.AnyAsync(x => x.Id != id, ct))
            throw new OnlineTestSystem.Core.Services.TestConfigurationException(
                "At least one test model must remain configured.");

        string deletedName = item.ModelName;
        db.VacuumSettings.Remove(item);

        var runtime = await db.RuntimeSettings.FirstOrDefaultAsync(ct);
        if (runtime != null && string.Equals(runtime.ActiveModelName, deletedName, StringComparison.OrdinalIgnoreCase))
        {
            var fallback = await db.VacuumSettings
                .Where(x => x.Id != id)
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync(ct);
            if (fallback != null) runtime.ActiveModelName = fallback.ModelName;
        }
        return true;
    }

    private static async Task ApplyCalibrationAsync(AppDbContext db, CalibrationProfile profile, CancellationToken ct)
    {
        var existing = await db.CalibrationProfiles.FirstOrDefaultAsync(x => x.ProfileKey == profile.ProfileKey, ct);
        if (existing == null)
        {
            db.CalibrationProfiles.Add(profile);
            return;
        }

        existing.KP2 = profile.KP2;
        existing.KEta = profile.KEta;
        existing.KOpenQ = profile.KOpenQ;
        existing.KOpenCur = profile.KOpenCur;
        existing.KOpenPow = profile.KOpenPow;
        existing.KShutH = profile.KShutH;
        existing.KRpm = profile.KRpm;
        existing.StandardVoltage = profile.StandardVoltage;
    }

    private static async Task ApplyRuntimeSettingsAsync(AppDbContext db, AppRuntimeSettings settings, CancellationToken ct)
    {
        var existing = await db.RuntimeSettings.FirstOrDefaultAsync(ct);
        if (existing == null)
        {
            db.RuntimeSettings.Add(settings);
            return;
        }

        existing.ActiveModelName = settings.ActiveModelName;
        // 以下 11 项已迁移到 VacuumModelSetting（按机型独立维护），
        // 全局列不再参与运行时计算，也不再被覆盖写回——保留它们只为两件事：
        //   1) 老库升级时由迁移一次性回填到每个配方；
        //   2) 新建配方时的默认值来源（见 ModelSettingsViewModel）。
        // 因此这里刻意不复制，避免「改了配方却把全局值冲掉」。
        existing.Com4I4D = settings.Com4I4D;
        existing.Com218A = settings.Com218A;
        existing.Com871XC = settings.Com871XC;
        existing.ComDwsp = settings.ComDwsp;
        existing.ComPowerSupply = settings.ComPowerSupply;
        existing.ComAcPowerSource = settings.ComAcPowerSource;
        existing.EnablePowerSupply = settings.EnablePowerSupply;
        existing.PowerSupplyProtocol = settings.PowerSupplyProtocol;
        existing.EnableAcPowerSource = settings.EnableAcPowerSource;
        existing.IoChannelMapJson = settings.IoChannelMapJson;
        existing.UseMockHardware = settings.UseMockHardware;
        existing.EnableTempHumiSensor = settings.EnableTempHumiSensor;
        existing.DefaultTempC = settings.DefaultTempC;
        existing.DefaultHumidityRh = settings.DefaultHumidityRh;
        existing.DefaultPressureKpa = settings.DefaultPressureKpa;
        existing.EnvironmentProcessingPolicy = settings.EnvironmentProcessingPolicy;
        existing.Language = settings.Language;
        existing.LabelPrinterName = settings.LabelPrinterName;
        existing.AutoReconnect = settings.AutoReconnect;
        existing.AutoBackup = settings.AutoBackup;
        existing.BackupRetention = settings.BackupRetention;
        existing.BackupIntervalHours = settings.BackupIntervalHours;
        existing.BackupDirectory = settings.BackupDirectory;
        existing.SessionTimeoutMinutes = settings.SessionTimeoutMinutes;
        existing.AuditRetentionDays = settings.AuditRetentionDays;
    }

    private static async Task AttachAuditsAsync(
        AppDbContext db,
        IReadOnlyList<AuditEntry>? audits,
        CancellationToken ct)
    {
        if (audits == null) return;
        foreach (var audit in audits)
            await AuditChain.AttachAsync(db, audit, ct);
    }

    // ── 设备运维事件 ────────────────────────────────────────────────────

    public async Task AddDeviceEventAsync(DeviceEvent evt, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.DeviceEvents.Add(evt);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<DeviceEvent>> QueryDeviceEventsAsync(int take = 200, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.DeviceEvents.AsNoTracking()
            .OrderByDescending(x => x.Timestamp)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, 5000))
            .ToListAsync(ct);
    }

    public async Task<int> CountDeviceEventsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.DeviceEvents.AsNoTracking().CountAsync(ct);
    }

    /// <summary>清空事件；before 为空表示全部清空。</summary>
    public async Task<int> ClearDeviceEventsAsync(DateTime? before = null, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var query = db.DeviceEvents.AsQueryable();
        if (before.HasValue) query = query.Where(x => x.Timestamp < before.Value);
        return await query.ExecuteDeleteAsync(ct);
    }

    public async Task<ShiftStatistics> GetShiftStatisticsAsync(CancellationToken ct = default)    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.ShiftStatistics.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ShiftStatistics();
    }

    public async Task<ShiftStatistics> RecordTestResultAndUpdateStatsAsync(TestRecord record, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(record.RecId))
            record.RecId = OnlineTestSystem.Core.Services.TestRecordId.Create();

        using var statisticsWrite = await DatabaseWriteGate.EnterStatisticsAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);

        // 幂等保存：同一 RecId 已存在说明这条记录之前已经写成功（只是调用方没收到结果），
        // 直接返回当前产量，绝不能再改号插入或重复累计产量。
        if (await db.TestRecords.AsNoTracking().AnyAsync(x => x.RecId == record.RecId, ct))
            return await db.ShiftStatistics.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ShiftStatistics();

        db.TestRecords.Add(record);

        var stats = await db.ShiftStatistics.FirstOrDefaultAsync(ct);
        if (stats == null)
        {
            stats = new ShiftStatistics();
            db.ShiftStatistics.Add(stats);
        }

        if (string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase))
            stats.OkNum++;
        else
            stats.NgNum++;

        stats.TotalNum = stats.OkNum + stats.NgNum;
        stats.OkPercent = stats.TotalNum > 0 ? Math.Round(stats.OkNum * 100.0 / stats.TotalNum, 1) : 0;
        stats.UpdatedAt = DateTime.Now;

        // 记录与产量在同一个 SaveChanges（同一事务）里提交，避免只落一边。
        await db.SaveChangesAsync(ct);
        return stats;
    }

    public async Task<ShiftStatistics> ResetShiftStatisticsAsync(CancellationToken ct = default)
    {
        using var statisticsWrite = await DatabaseWriteGate.EnterStatisticsAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var stats = await db.ShiftStatistics.FirstOrDefaultAsync(ct);
        if (stats == null)
        {
            stats = new ShiftStatistics();
            db.ShiftStatistics.Add(stats);
        }
        stats.SerialNumber = "0";
        stats.TotalNum = 0;
        stats.OkNum = 0;
        stats.NgNum = 0;
        stats.OkPercent = 0;
        stats.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync(ct);
        return stats;
    }

    /// <summary>
    /// 保存班次号。条码开关已随配方走（<see cref="VacuumModelSetting.UseBarcode"/>），
    /// 这里不再写 <see cref="ShiftStatistics.UseSn"/>——该列仅作老库迁移的回填来源。
    /// </summary>
    public async Task SaveShiftSerialNumberAsync(string? serialNumber, CancellationToken ct = default)
    {
        if (serialNumber == null) return;
        using var statisticsWrite = await DatabaseWriteGate.EnterStatisticsAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var stats = await db.ShiftStatistics.FirstOrDefaultAsync(ct);
        if (stats == null)
        {
            stats = new ShiftStatistics();
            db.ShiftStatistics.Add(stats);
        }
        stats.SerialNumber = serialNumber;
        stats.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync(ct);
    }

    public async Task<(List<TestRecord> Records, int TotalCount)> QueryRecordsPagedAsync(
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate,
        int maxRows = 1000,
        int skipRows = 0,
        bool ngOnly = false,
        CancellationToken ct = default)
    {
        var page = await QueryRecordsPageAsync(
            LegacyQuery(queryType, keyword, fromDate, toDate, ngOnly),
            maxRows,
            skipRows,
            ct);
        return (page.Records, page.TotalCount);
    }

    public async Task<(List<TestRecord> Records, int TotalCount)> QueryRecordsPagedAsync(
        HistoryRecordQuery query,
        int maxRows = 1000,
        int skipRows = 0,
        CancellationToken ct = default)
    {
        var page = await QueryRecordsPageAsync(query, maxRows, skipRows, ct);
        return (page.Records, page.TotalCount);
    }

    /// <summary>
    /// 分页查询并一次返回全量 OK/NG 计数。所有条件（含测量项与规格版本）都下推为 SQL 谓词：
    /// 测量项命中保存时写入的位掩码列，规格版本命中 SpecVersionKey 列，不再全量拉内存解析 JSON。
    /// </summary>
    public async Task<HistoryRecordPage> QueryRecordsPageAsync(
        HistoryRecordQuery query,
        int maxRows = 1000,
        int skipRows = 0,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var q = BuildRecordQuery(db, query);
        int pageSize = Math.Clamp(maxRows, 1, 5000);
        int offset = Math.Max(0, skipRows);

        var (total, ok, ng) = await CountRecordsAsync(q, ct);
        var rows = total == 0
            ? new List<TestRecord>()
            : await q
                .OrderByDescending(x => x.AddTime)
                .ThenByDescending(x => x.RecId)
                .Skip(offset)
                .Take(pageSize)
                .ToListAsync(ct);

        return new HistoryRecordPage(rows, total, ok, ng);
    }

    public async Task<List<TestRecord>> QueryRecordsAsync(
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate,
        bool ngOnly = false,
        CancellationToken ct = default)
    {
        return await QueryRecordsAsync(
            LegacyQuery(queryType, keyword, fromDate, toDate, ngOnly),
            ct);
    }

    public async Task<List<TestRecord>> QueryRecordsAsync(
        HistoryRecordQuery query,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var q = BuildRecordQuery(db, query);
        return await q
            .OrderByDescending(x => x.AddTime)
            .ThenByDescending(x => x.RecId)
            .ToListAsync(ct);
    }

    /// <summary>全量结果统计：不受分页影响，供历史页顶部良率摘要使用。</summary>
    public async Task<(int Total, int Ok, int Ng)> GetRecordCountsAsync(
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate,
        bool ngOnly = false,
        CancellationToken ct = default)
    {
        return await GetRecordCountsAsync(
            LegacyQuery(queryType, keyword, fromDate, toDate, ngOnly),
            ct);
    }

    public async Task<(int Total, int Ok, int Ng)> GetRecordCountsAsync(
        HistoryRecordQuery query,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var q = BuildRecordQuery(db, query);
        return await CountRecordsAsync(q, ct);
    }

    /// <summary>按 SN 精确查询测试记录，用于详情抽屉中的同 SN 复测链。</summary>
    public async Task<List<TestRecord>> GetRecordsBySnAsync(
        string sn,
        int maxRows = 50,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await GetRecordsBySnAsync(db, sn, maxRows, ct);
    }

    private static async Task<List<TestRecord>> GetRecordsBySnAsync(
        AppDbContext db,
        string sn,
        int maxRows,
        CancellationToken ct)
    {
        string value = (sn ?? string.Empty).Trim();
        if (value.Length == 0) return new List<TestRecord>();

        // 列级 COLLATE NOCASE 让等值比较直接命中 Sn 索引，不再包 Collate 导致索引失效。
        return await db.TestRecords.AsNoTracking()
            .Where(x => x.Sn == value)
            .OrderByDescending(x => x.AddTime)
            .ThenByDescending(x => x.RecId)
            .Take(Math.Clamp(maxRows, 1, 500))
            .ToListAsync(ct);
    }

    /// <summary>
    /// 详情抽屉的一次性数据加载：同 SN 复测链 + 当前运行数据 + 对比运行数据。
    /// 共用同一个 DbContext，把原先多次新建上下文（同 SN、当前运行、对比候选、对比运行）
    /// 合并为一次调用；sameSnMaxRows ≤ 0 表示 SN 不可追溯，跳过同 SN 查询。
    /// 详情与对比都不使用 TestEvent / TestDeviceSnapshot，因此不读取这两张表。
    /// </summary>
    public async Task<HistoryDetailBundle> GetHistoryDetailBundleAsync(
        TestRecord record,
        int sameSnMaxRows = 51,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        await using var db = await _factory.CreateDbContextAsync(ct);

        List<TestRecord> sameSn = sameSnMaxRows > 0
            ? await GetRecordsBySnAsync(db, record.Sn, sameSnMaxRows, ct)
            : new List<TestRecord>();

        var data = await LoadTestRunDataAsync(db, record.RecId, includeEventsAndDevice: false, ct);
        TestRunData? comparison = null;
        if (data != null)
        {
            var candidate = await FindComparisonRunAsync(db, record, ct);
            if (candidate != null)
            {
                comparison = await LoadTestRunDataAsync(
                    db, candidate.RecId, includeEventsAndDevice: false, ct);
            }
        }

        return new HistoryDetailBundle(sameSn, data, comparison);
    }

    private static IQueryable<TestRecord> BuildRecordQuery(
        AppDbContext db,
        HistoryRecordQuery query)
    {
        IQueryable<TestRecord> q = db.TestRecords.AsNoTracking();

        // 字段条件与时间条件相互独立、可叠加（原 ByTimeRange 互斥分支导致"填了关键字却查全部"）。
        var term = query.Keyword?.Trim() ?? string.Empty;
        switch (query.QueryType)
        {
            case HistoryQueryType.ByRecId when !string.IsNullOrEmpty(term):
                q = q.Where(x => x.RecId == term);
                break;
            // 关键字改前缀匹配：SQLite 只能对 `LIKE '前缀%'`（单参数）走 NOCASE 索引，
            // `Contains` 生成的 `%x%` 无论怎么建索引都是全表扫描。
            case HistoryQueryType.BySn when !string.IsNullOrEmpty(term):
            {
                string pattern = PrefixLikePattern(term);
                q = q.Where(x => EF.Functions.Like(x.Sn, pattern, "\\"));
                break;
            }
            case HistoryQueryType.ByModelName when !string.IsNullOrEmpty(term):
            {
                string pattern = PrefixLikePattern(term);
                q = q.Where(x => EF.Functions.Like(x.ModelName, pattern, "\\"));
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(query.ModelName))
        {
            string modelName = query.ModelName.Trim();
            q = q.Where(x => x.ModelName == modelName);
        }
        if (query.LineNum.HasValue)
            q = q.Where(x => x.LineNum == query.LineNum.Value);
        if (query.FromInclusive.HasValue)
            q = q.Where(x => x.AddTime >= query.FromInclusive.Value);
        if (query.ToExclusive.HasValue)
            q = q.Where(x => x.AddTime < query.ToExclusive.Value);
        if (!string.IsNullOrWhiteSpace(query.Result))
        {
            string result = query.Result.Trim();
            q = q.Where(x => x.TestValue == result);
        }
        if (!string.IsNullOrWhiteSpace(query.Standard))
        {
            string standard = query.Standard.Trim();
            q = q.Where(x => x.Standard == standard);
        }
        if (!string.IsNullOrWhiteSpace(query.RecId))
        {
            string recId = query.RecId.Trim();
            q = q.Where(x => x.RecId == recId);
        }
        if (!string.IsNullOrWhiteSpace(query.SpecVersionKey))
        {
            string versionKey = query.SpecVersionKey;
            q = q.Where(x => x.SpecVersionKey == versionKey);
        }
        if (!string.IsNullOrWhiteSpace(query.ItemKey))
        {
            if (string.Equals(query.ItemKey, QualityStatisticsKeys.UnknownReason, StringComparison.Ordinal))
            {
                // NG 但定位不到任何超差项
                q = q.Where(x => x.TestValue == "NG" && (x.NgItemMask ?? 0) == 0);
            }
            else
            {
                int bit = TestRecordItemIndex.BitOf(query.ItemKey);
                if (bit == 0)
                    return q.Where(_ => false);
                q = query.ItemMustBeNg
                    ? q.Where(x => ((x.NgItemMask ?? 0) & bit) != 0)
                    : q.Where(x => ((x.MeasuredItemMask ?? 0) & bit) != 0);
            }
        }
        return q;
    }

    /// <summary>生成 LIKE 前缀模式并转义通配符，保证用户输入的 % _ \ 按字面量匹配。</summary>
    private static string PrefixLikePattern(string term)
        => term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    private static HistoryRecordQuery LegacyQuery(
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate,
        bool ngOnly)
        => new(
            QueryType: queryType,
            Keyword: keyword,
            FromInclusive: fromDate?.Date,
            ToExclusive: toDate.HasValue ? toDate.Value.Date.AddDays(1) : null,
            Result: ngOnly ? "NG" : null);

    /// <summary>
    /// 一次查询同时拿到总数与 OK/NG 计数：SUM(CASE WHEN ...) 只扫一遍命中集合，替代三次全表 COUNT。
    /// TestValue 列是 COLLATE NOCASE，因此大小写混合的 "ok"/"Ok" 与此前内存统计口径一致。
    /// 空集合时 GroupBy 无行返回，按 (0,0,0) 处理。
    /// </summary>
    private static async Task<(int Total, int Ok, int Ng)> CountRecordsAsync(
        IQueryable<TestRecord> query,
        CancellationToken ct)
    {
        var row = await query
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Ok = g.Sum(x => x.TestValue == "OK" ? 1 : 0),
                Ng = g.Sum(x => x.TestValue == "NG" ? 1 : 0)
            })
            .FirstOrDefaultAsync(ct);
        return row == null ? (0, 0, 0) : (row.Total, row.Ok, row.Ng);
    }

    // ── 原始采样数据（TestRun / TestStepRecord / TestSample / TestEvent / 计算与设备快照）──

    /// <summary>
    /// 保存一次测试的原始运行数据。按 RecId 幂等：已存在则直接返回，不重复插入。
    /// EF 的 SQLite Provider 批大小为 1（每行一次 INSERT 往返），样本上千行时会把测试收尾拖到秒级；
    /// 这里改为单连接单事务、按 EF 模型元数据生成并预编译 INSERT，逐行只换参数值，一次提交。
    /// </summary>
    public async Task SaveTestRunAsync(TestRunData data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Run);
        if (string.IsNullOrWhiteSpace(data.Run.RecId))
            throw new ArgumentException("TestRun.RecId is required.", nameof(data));

        using var statisticsWrite = await DatabaseWriteGate.EnterStatisticsAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);

        if (await db.TestRuns.AsNoTracking().AnyAsync(x => x.RecId == data.Run.RecId, ct))
            return;

        data.Run.CreatedAt = data.Run.CreatedAt == default ? DateTime.Now : data.Run.CreatedAt;
        data.Run.SampleCount = data.Samples.Count;
        data.Run.AbnormalSampleCount = data.Samples.Count(x =>
            !string.Equals(x.Quality, "Ok", StringComparison.OrdinalIgnoreCase));
        data.Run.StepCount = data.Steps.Count;

        foreach (var step in data.Steps)
            step.RunRecId = data.Run.RecId;
        foreach (var sample in data.Samples)
            sample.RunRecId = data.Run.RecId;
        foreach (var ev in data.Events)
            ev.RunRecId = data.Run.RecId;
        if (data.Calculation != null)
            data.Calculation.RunRecId = data.Run.RecId;
        if (data.Device != null)
            data.Device.RunRecId = data.Run.RecId;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var connection = db.Database.GetDbConnection();
        var tx = transaction.GetDbTransaction();

        await InsertRowsAsync(db, connection, tx, new[] { data.Run }, ct);
        await InsertRowsAsync(db, connection, tx, data.Steps, ct);
        await InsertRowsAsync(db, connection, tx, data.Samples, ct);
        await InsertRowsAsync(db, connection, tx, data.Events, ct);
        if (data.Calculation != null)
            await InsertRowsAsync(db, connection, tx, new[] { data.Calculation }, ct);
        if (data.Device != null)
            await InsertRowsAsync(db, connection, tx, new[] { data.Device }, ct);

        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// 生成并预编译一条 INSERT，复用同一个连接/事务逐行执行；列名与列序取自 EF 模型，
    /// 与查询侧映射保持同源，新增列时不会悄悄写漏。只跳过数据库生成的整型主键。
    /// </summary>
    private static async Task InsertRowsAsync<TEntity>(
        AppDbContext db, DbConnection connection, DbTransaction transaction,
        IEnumerable<TEntity> rows, CancellationToken ct)
        where TEntity : class
    {
        var entityType = db.Model.FindEntityType(typeof(TEntity))
            ?? throw new InvalidOperationException($"Entity type {typeof(TEntity).Name} is not configured in the model.");
        string table = entityType.GetTableName()
            ?? throw new InvalidOperationException($"Entity type {typeof(TEntity).Name} has no table mapping.");

        var properties = entityType.GetProperties()
            .Where(p => p.PropertyInfo != null && !IsStoreGeneratedKey(p))
            .ToList();
        if (properties.Count == 0) return;

        string columns = string.Join(", ", properties.Select(p => $"\"{p.GetColumnName()}\""));
        string parameters = string.Join(", ", properties.Select((_, index) => $"$p{index}"));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"INSERT INTO \"{table}\" ({columns}) VALUES ({parameters})";

        var values = new DbParameter[properties.Count];
        for (int i = 0; i < properties.Count; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"$p{i}";
            command.Parameters.Add(parameter);
            values[i] = parameter;
        }
        await command.PrepareAsync(ct);

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < properties.Count; i++)
            {
                var property = properties[i];
                object? value = property.PropertyInfo!.GetValue(row);
                if (value != null)
                {
                    var converter = property.GetValueConverter();
                    if (converter != null) value = converter.ConvertToProvider(value);
                    if (value is Enum) value = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                }
                values[i].Value = value ?? DBNull.Value;
            }
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    private static bool IsStoreGeneratedKey(IProperty property)
    {
        if (!property.IsPrimaryKey()) return false;
        var type = property.ClrType;
        bool integral = type == typeof(long) || type == typeof(int)
                        || type == typeof(short) || type == typeof(byte);
        return integral && property.ValueGenerated.HasFlag(ValueGenerated.OnAdd);
    }

    public async Task<TestRun?> GetTestRunAsync(string recId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestRuns.AsNoTracking().FirstOrDefaultAsync(x => x.RecId == recId, ct);
    }

    public async Task<TestRunData?> GetTestRunDataAsync(string recId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await LoadTestRunDataAsync(db, recId, includeEventsAndDevice: true, ct);
    }

    /// <summary>
    /// 在给定上下文中加载一次运行的完整数据。详情与对比只需 Run/Steps/Samples/Calculation，
    /// 跳过 Events 与 Device 快照查询以减少每次详情加载的往返。
    /// </summary>
    private static async Task<TestRunData?> LoadTestRunDataAsync(
        AppDbContext db,
        string recId,
        bool includeEventsAndDevice,
        CancellationToken ct)
    {
        var run = await db.TestRuns.AsNoTracking().FirstOrDefaultAsync(x => x.RecId == recId, ct);
        if (run == null) return null;

        var data = new TestRunData
        {
            Run = run,
            Steps = await db.TestStepRecords.AsNoTracking()
                .Where(x => x.RunRecId == recId).OrderBy(x => x.StepOrder).ThenBy(x => x.Id).ToListAsync(ct),
            Samples = await db.TestSamples.AsNoTracking()
                .Where(x => x.RunRecId == recId).OrderBy(x => x.ElapsedMs).ThenBy(x => x.Sequence).ToListAsync(ct),
            Calculation = await db.TestCalculationSnapshots.AsNoTracking()
                .FirstOrDefaultAsync(x => x.RunRecId == recId, ct)
        };
        if (includeEventsAndDevice)
        {
            data.Events = await db.TestEvents.AsNoTracking()
                .Where(x => x.RunRecId == recId).OrderBy(x => x.ElapsedMs).ThenBy(x => x.Id).ToListAsync(ct);
            data.Device = await db.TestDeviceSnapshots.AsNoTracking()
                .FirstOrDefaultAsync(x => x.RunRecId == recId, ct);
        }
        // 数据质量报告落库在计算快照中（算法参数/方法/逐信号结果），读取时还原为结构化对象。
        data.DataQuality = DataQualityReportJson.Deserialize(data.Calculation?.DataQualityJson);
        return data;
    }

    public async Task<List<TestSample>> GetTestSamplesAsync(string recId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestSamples.AsNoTracking()
            .Where(x => x.RunRecId == recId).OrderBy(x => x.ElapsedMs).ThenBy(x => x.Sequence).ToListAsync(ct);
    }

    public async Task<List<TestStepRecord>> GetTestStepsAsync(string recId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestStepRecords.AsNoTracking()
            .Where(x => x.RunRecId == recId).OrderBy(x => x.StepOrder).ThenBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<List<TestEvent>> GetTestEventsAsync(string recId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestEvents.AsNoTracking()
            .Where(x => x.RunRecId == recId).OrderBy(x => x.ElapsedMs).ThenBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<long> GetTestRunArchiveBytesAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestRuns.AsNoTracking().SumAsync(x => (long?)x.ArchiveBytes, ct) ?? 0;
    }

    /// <summary>为对比功能挑选参考运行：优先同机型相反结果（OK ↔ NG），其次同 SN 最近一次。</summary>
    public async Task<TestRun?> FindComparisonRunAsync(TestRecord record, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await FindComparisonRunAsync(db, record, ct);
    }

    private static async Task<TestRun?> FindComparisonRunAsync(
        AppDbContext db,
        TestRecord record,
        CancellationToken ct)
    {
        string opposite = string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase) ? "NG" : "OK";

        var candidate = await db.TestRuns.AsNoTracking()
            .Where(x => x.RecId != record.RecId && x.ModelName == record.ModelName
                        && x.TestValue == opposite)
            .OrderByDescending(x => x.StartedAt)
            .FirstOrDefaultAsync(ct);
        if (candidate != null) return candidate;

        if (!string.IsNullOrWhiteSpace(record.Sn))
        {
            candidate = await db.TestRuns.AsNoTracking()
                .Where(x => x.RecId != record.RecId && x.Sn == record.Sn)
                .OrderByDescending(x => x.StartedAt)
                .FirstOrDefaultAsync(ct);
            if (candidate != null) return candidate;
        }

        return await db.TestRuns.AsNoTracking()
            .Where(x => x.RecId != record.RecId && x.ModelName == record.ModelName)
            .OrderByDescending(x => x.StartedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<TestRunComparison?> CompareTestRunsAsync(
        string recIdA, string recIdB, CancellationToken ct = default)
    {
        var a = await GetTestRunDataAsync(recIdA, ct);
        var b = await GetTestRunDataAsync(recIdB, ct);
        return a == null || b == null ? null : TestRunComparer.Compare(a, b);
    }
}
