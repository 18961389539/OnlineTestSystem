using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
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
    bool LegacySpecOnly = false);

/// <summary>一次历史分页查询的记录与全量计数。</summary>
public sealed record HistoryRecordPage(
    List<TestRecord> Records,
    int TotalCount,
    int OkCount,
    int NgCount);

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
                    "CfgErrActiveModelMissing",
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
                "CfgErrCalibrationProfilesMissing",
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

        existing.LineNum = model.LineNum;
        existing.OpenPowerHi = model.OpenPowerHi;
        existing.OpenPowerLo = model.OpenPowerLo;
        existing.QHi = model.QHi;
        existing.QLo = model.QLo;
        existing.EfficHi = model.EfficHi;
        existing.EfficLo = model.EfficLo;
        existing.P2Hi = model.P2Hi;
        existing.P2Lo = model.P2Lo;
        existing.VacuumHi = model.VacuumHi;
        existing.VacuumLo = model.VacuumLo;
        existing.P3Hi = model.P3Hi;
        existing.P3Lo = model.P3Lo;
        existing.OpenCurHi = model.OpenCurHi;
        existing.OpenCurLo = model.OpenCurLo;
        existing.PHosize = model.PHosize;
        existing.PHosize2 = model.PHosize2;
        existing.PHosize3 = model.PHosize3;
        existing.OpenHosize = model.OpenHosize;
        existing.QTime = model.QTime;
        existing.EtaTime = model.EtaTime;
        existing.EtaTime2 = model.EtaTime2;
        existing.EtaTime3 = model.EtaTime3;
        existing.VacTime = model.VacTime;
        existing.RotateVol = model.RotateVol;
        existing.UnitIsLiterPerSec = model.UnitIsLiterPerSec;
        existing.NgTime = model.NgTime;
        existing.EnableOpenTest = model.EnableOpenTest;
        existing.EnableEta1Test = model.EnableEta1Test;
        existing.EnableEta2Test = model.EnableEta2Test;
        existing.EnableEta3Test = model.EnableEta3Test;
        existing.EnableVacTest = model.EnableVacTest;
        existing.LegacyDivideMaxHBy3 = model.LegacyDivideMaxHBy3;
        existing.DcVoltageThreshold = model.DcVoltageThreshold;
        existing.DcSeriesMultiplier = model.DcSeriesMultiplier;
        existing.UseBarcode = model.UseBarcode;
        existing.LabelWidthMm = model.LabelWidthMm;
        existing.LabelHeightMm = model.LabelHeightMm;
        existing.AutoPrintLabel = model.AutoPrintLabel;
        existing.CalibrationProfileKey = model.CalibrationProfileKey?.Trim() ?? string.Empty;
        existing.StepOrder = model.StepOrder?.Trim() ?? string.Empty;

        // 分步限值：按步骤 upsert。老配方缺步骤时先补齐（用旧共享值），
        // 再覆盖本次提交的步骤，保证「只改了一档」不会把其它档清空。
        existing.EnsureStepLimits();
        foreach (var incoming in model.StepLimits)
        {
            var target = existing.StepLimits.FirstOrDefault(
                x => string.Equals(x.Step, incoming.Step, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                target = new ModelStepLimit { Step = incoming.Step };
                existing.StepLimits.Add(target);
            }

            target.PowerLo = incoming.PowerLo;
            target.PowerHi = incoming.PowerHi;
            target.CurLo = incoming.CurLo;
            target.CurHi = incoming.CurHi;
            target.QLo = incoming.QLo;
            target.QHi = incoming.QHi;
            target.VacLo = incoming.VacLo;
            target.VacHi = incoming.VacHi;
            target.P2Lo = incoming.P2Lo;
            target.P2Hi = incoming.P2Hi;
            target.EfficLo = incoming.EfficLo;
            target.EfficHi = incoming.EfficHi;
            target.JudgedItems = incoming.JudgedItems ?? string.Empty;
        }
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
        existing.UseMockHardware = settings.UseMockHardware;
        existing.EnableTempHumiSensor = settings.EnableTempHumiSensor;
        existing.DefaultTempC = settings.DefaultTempC;
        existing.DefaultHumidityRh = settings.DefaultHumidityRh;
        existing.DefaultPressureKpa = settings.DefaultPressureKpa;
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
    /// 分页查询并一次返回全量 OK/NG 计数。测量项或规格版本过滤需要复用同一套
    /// TestReportDataBuilder 口径，因此这类查询会在内存中解析一次候选记录。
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

        if (RequiresRecordAnalysis(query))
        {
            var matching = await FilterAnalyzedRecordsAsync(db, q, query, ct);
            matching = matching
                .OrderByDescending(x => x.AddTime)
                .ThenByDescending(x => x.RecId)
                .ToList();

            return new HistoryRecordPage(
                matching.Skip(offset).Take(pageSize).ToList(),
                matching.Count,
                CountResult(matching, "OK"),
                CountResult(matching, "NG"));
        }

        int total = await q.CountAsync(ct);
        int ok = await q.CountAsync(
            x => EF.Functions.Collate(x.TestValue, "NOCASE") == "OK", ct);
        int ng = await q.CountAsync(
            x => EF.Functions.Collate(x.TestValue, "NOCASE") == "NG", ct);
        var rows = await q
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
        if (RequiresRecordAnalysis(query))
        {
            var matching = await FilterAnalyzedRecordsAsync(db, q, query, ct);
            return matching
                .OrderByDescending(x => x.AddTime)
                .ThenByDescending(x => x.RecId)
                .ToList();
        }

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
        if (RequiresRecordAnalysis(query))
        {
            var matching = await FilterAnalyzedRecordsAsync(db, q, query, ct);
            return (
                matching.Count,
                CountResult(matching, "OK"),
                CountResult(matching, "NG"));
        }

        int total = await q.CountAsync(ct);
        int ok = await q.CountAsync(x => EF.Functions.Collate(x.TestValue, "NOCASE") == "OK", ct);
        int ng = await q.CountAsync(x => EF.Functions.Collate(x.TestValue, "NOCASE") == "NG", ct);
        return (total, ok, ng);
    }

    /// <summary>按 SN 精确查询测试记录，用于详情抽屉中的同 SN 复测链。</summary>
    public async Task<List<TestRecord>> GetRecordsBySnAsync(
        string sn,
        int maxRows = 50,
        CancellationToken ct = default)
    {
        string value = (sn ?? string.Empty).Trim();
        if (value.Length == 0) return new List<TestRecord>();

        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestRecords.AsNoTracking()
            .Where(x => EF.Functions.Collate(x.Sn, "NOCASE") == value)
            .OrderByDescending(x => x.AddTime)
            .ThenByDescending(x => x.RecId)
            .Take(Math.Clamp(maxRows, 1, 500))
            .ToListAsync(ct);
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
            case HistoryQueryType.BySn when !string.IsNullOrEmpty(term):
                q = q.Where(x => x.Sn.Contains(term));
                break;
            case HistoryQueryType.ByModelName when !string.IsNullOrEmpty(term):
                q = q.Where(x => x.ModelName.Contains(term));
                break;
        }

        if (!string.IsNullOrWhiteSpace(query.ModelName))
        {
            string modelName = query.ModelName.Trim();
            q = q.Where(x => EF.Functions.Collate(x.ModelName, "NOCASE") == modelName);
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
            q = q.Where(x => EF.Functions.Collate(x.TestValue, "NOCASE") == result);
        }
        return q;
    }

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

    private static bool RequiresRecordAnalysis(HistoryRecordQuery query)
        => !string.IsNullOrWhiteSpace(query.ItemKey)
           || !string.IsNullOrWhiteSpace(query.SpecVersionKey)
           || query.LegacySpecOnly;

    private static async Task<List<TestRecord>> FilterAnalyzedRecordsAsync(
        AppDbContext db,
        IQueryable<TestRecord> candidates,
        HistoryRecordQuery query,
        CancellationToken ct)
    {
        var records = await candidates.ToListAsync(ct);
        if (records.Count == 0) return records;

        var models = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .ToListAsync(ct);
        var modelByName = models
            .GroupBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var builder = new TestReportDataBuilder();

        var filtered = new List<TestRecord>(records.Count);
        foreach (var record in records)
        {
            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            if (query.LegacySpecOnly && snapshot != null) continue;
            if (!string.IsNullOrWhiteSpace(query.SpecVersionKey))
            {
                if (snapshot == null
                    || !string.Equals(
                        QualityStatisticsService.SnapshotKey(snapshot),
                        query.SpecVersionKey,
                        StringComparison.Ordinal))
                    continue;
            }

            if (!string.IsNullOrWhiteSpace(query.ItemKey))
            {
                modelByName.TryGetValue(record.ModelName ?? string.Empty, out var model);
                var items = builder.BuildMeasuredItems(record, model);
                if (string.Equals(
                        query.ItemKey,
                        QualityStatisticsKeys.UnknownReason,
                        StringComparison.Ordinal))
                {
                    if (!string.Equals(record.TestValue, "NG", StringComparison.OrdinalIgnoreCase)
                        || items.Any(x => x.Status == JudgementStatus.Ng))
                        continue;
                }
                else if (query.ItemMustBeNg)
                {
                    if (!items.Any(x =>
                            string.Equals(x.Key, query.ItemKey, StringComparison.Ordinal)
                            && x.Status == JudgementStatus.Ng))
                        continue;
                }
                else if (!items.Any(x =>
                             string.Equals(x.Key, query.ItemKey, StringComparison.Ordinal)))
                {
                    continue;
                }
            }

            filtered.Add(record);
        }

        return filtered;
    }

    private static int CountResult(IEnumerable<TestRecord> records, string result)
    {
        int count = 0;
        foreach (var record in records)
        {
            if (string.Equals(record.TestValue, result, StringComparison.OrdinalIgnoreCase))
                count++;
        }
        return count;
    }
}
