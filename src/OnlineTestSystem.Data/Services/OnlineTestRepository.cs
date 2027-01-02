using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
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

/// <summary>
/// 历史列表轻量行：只包含表格实际显示的字段，不带规格快照/采样 JSON/报告/操作员等大字段。
/// 详情、打印与导出需要完整记录时按 RecId 或可见行号单独查询。
/// </summary>
public sealed class HistoryRecordRow
{
    public string RecId { get; init; } = string.Empty;
    public string Sn { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public DateTime AddTime { get; init; }
    public string TestValue { get; init; } = string.Empty;
    public int LineNum { get; init; }
    public double TestOpenPower { get; init; }
    public double TestOpenCurrent { get; init; }
    public double TestQ { get; init; }
    public double TestP2 { get; init; }
    public double TestEta { get; init; }
    public double TestVacuum { get; init; }
    public double TestCur1 { get; init; }
    public double TestPow1 { get; init; }
    public double TestQ1 { get; init; }
    public double TestVacuum1 { get; init; }
    public string Unit { get; init; } = "L/s";
}

/// <summary>历史分页统计聚合结果（用于 SqlQueryRaw 映射，避免 EF GroupBy 生成临时 B-Tree）。</summary>
public sealed class HistoryRecordCountRow
{
    public int Total { get; set; }
    public int Ok { get; set; }
    public int Ng { get; set; }
}

/// <summary>一次历史分页查询的记录与全量计数。</summary>
public sealed record HistoryRecordPage(
    List<HistoryRecordRow> Records,
    int TotalCount,
    int OkCount,
    int NgCount);

/// <summary>
/// 历史列表游标：上一页最后一行按 (AddTime DESC, RecId DESC) 排序的键，
/// 下一页取严格位于该键之后（更旧）的行，避免深分页 OFFSET 与新增记录造成的重复。
/// </summary>
public readonly record struct HistoryRecordCursor(DateTime AddTime, string RecId);

/// <summary>游标分页结果：只含当前页与是否还有下一页，不重复执行全量统计。</summary>
public sealed record HistoryRecordSlice(
    List<HistoryRecordRow> Records,
    bool HasMore,
    HistoryRecordCursor? NextCursor);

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
    private readonly ITestRecordIndexBackfillState? _backfillState;

    /// <summary>历史列表轻量投影：列表分页与游标分页共用，保证列集合与显示字段一致。</summary>
    private static readonly Expression<Func<TestRecord, HistoryRecordRow>> HistoryRowProjection = x => new HistoryRecordRow
    {
        RecId = x.RecId,
        Sn = x.Sn,
        ModelName = x.ModelName,
        AddTime = x.AddTime,
        TestValue = x.TestValue,
        LineNum = x.LineNum,
        TestOpenPower = x.TestOpenPower,
        TestOpenCurrent = x.TestOpenCurrent,
        TestQ = x.TestQ,
        TestP2 = x.TestP2,
        TestEta = x.TestEta,
        TestVacuum = x.TestVacuum,
        TestCur1 = x.TestCur1,
        TestPow1 = x.TestPow1,
        TestQ1 = x.TestQ1,
        TestVacuum1 = x.TestVacuum1,
        Unit = x.Unit
    };

    public OnlineTestRepository(
        IDbContextFactory<AppDbContext> factory,
        ITestRecordIndexBackfillState? backfillState = null)
    {
        _factory = factory;
        _backfillState = backfillState;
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
        foreach (var m in models)
        {
            m.EnsureStepLimits();
            NormalizeLegacyModelDefaults(m);
        }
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
            NormalizeLegacyModelDefaults(found);
            return found;
        }
        var fallback = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .FirstOrDefaultAsync(ct) ?? new VacuumModelSetting();
        fallback.EnsureStepLimits();
        NormalizeLegacyModelDefaults(fallback);
        return fallback;
    }

    /// <summary>
    /// 旧配方读取兼容：断电复位电流阈值早期允许保存为 0，但引擎判据是
    /// 「电流 ≤ 阈值」才确认复位，0 A 实际永远等不到复位。读取时按默认 0.05 A 解释，
    /// 避免升级后旧配方直接被运行期校验拒绝；下次保存会把合法值写回。
    /// </summary>
    private static void NormalizeLegacyModelDefaults(VacuumModelSetting model)
    {
        if (!double.IsFinite(model.PowerOffResetCurrentA) || model.PowerOffResetCurrentA <= 0)
            model.PowerOffResetCurrentA = 0.05;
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
        if (model != null)
        {
            model.EnsureStepLimits();
            NormalizeLegacyModelDefaults(model);
        }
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

    /// <summary>
    /// 读取两套箱型标定系数（旧程序口径）：BoxB = IEC62885-2（B 箱），BoxA = ASTM F558（A 箱）。
    /// 新库由迁移/种子保证两行都存在；旧库缺行时按 Amend3a→B、Amend3b→A、Default→B 做兼容回退。
    /// </summary>
    public async Task<(CalibrationProfile BoxB, CalibrationProfile BoxA)> GetCalibrationProfilesAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var all = await db.CalibrationProfiles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        if (all.Count == 0)
            throw new OnlineTestSystem.Core.Services.TestConfigurationException(
                ConfigErrorCodes.CalibrationProfilesMissing,
                "The calibration coefficients must be configured.");

        var boxB = FindProfile(all, CalibrationProfile.BoxBProfileKey)
                   ?? FindProfile(all, CalibrationProfile.DefaultProfileKey)
                   ?? FindProfile(all, "Amend3a")
                   ?? all[0];
        var boxA = FindProfile(all, CalibrationProfile.BoxAProfileKey)
                   ?? FindProfile(all, "Amend3b")
                   ?? FindProfile(all, CalibrationProfile.DefaultProfileKey)
                   ?? boxB;
        return (boxB, boxA);
    }

    /// <summary>读取指定箱型的标定系数。</summary>
    public async Task<CalibrationProfile> GetCalibrationProfileAsync(TestBox box, CancellationToken ct = default)
    {
        var (boxB, boxA) = await GetCalibrationProfilesAsync(ct);
        return box == TestBox.A ? boxA : boxB;
    }

    /// <summary>兼容旧调用：默认取 B 箱（IEC62885-2）标定系数。</summary>
    public Task<CalibrationProfile> GetCalibrationProfileAsync(CancellationToken ct = default)
        => GetCalibrationProfileAsync(TestBox.B, ct);

    private static CalibrationProfile? FindProfile(IEnumerable<CalibrationProfile> profiles, string key)
        => profiles.FirstOrDefault(x => string.Equals(x.ProfileKey?.Trim(), key, StringComparison.OrdinalIgnoreCase));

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

    /// <summary>多套标定档与对应审计同事务提交（设备间传递包导入）。</summary>
    public async Task SaveCalibrationProfilesWithAuditAsync(
        IReadOnlyList<CalibrationProfile> profiles,
        AuditEntry? audit,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        foreach (var profile in profiles)
            await ApplyCalibrationAsync(db, profile, ct);
        if (audit != null) await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AppRuntimeSettings> GetRuntimeSettingsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var settings = await db.RuntimeSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AppRuntimeSettings();
        // 环境处理策略旧值归一化（模拟硬件能力的实装开关在 HardwareManager 内，产品运行时不会启用）。
        settings.EnvironmentProcessingPolicy = EnvironmentPolicy.Production;
        return settings;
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

    /// <summary>
    /// 运行时设置、报告站配置与审计同事务提交（系统设置页一次保存）。
    /// 报告站配置为 null 时只保存运行时设置；任一部分失败整个事务回滚，不会出现只写入一半。
    /// </summary>
    public async Task SaveRuntimeSettingsAndStationProfileWithAuditAsync(
        AppRuntimeSettings settings,
        ReportStationProfile? profile,
        AuditEntry? audit,
        CancellationToken ct = default)
    {
        using var auditWrite = await DatabaseWriteGate.EnterAuditAsync(ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        await ApplyRuntimeSettingsAsync(db, settings, ct);
        if (profile != null) await ApplyReportStationProfileAsync(db, profile, ct);
        if (audit != null) await AuditChain.AttachAsync(db, audit, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>报告站配置的统一写入逻辑（系统设置页与报告服务共用，避免两处字段复制漂移）。</summary>
    internal static async Task<ReportStationProfile> ApplyReportStationProfileAsync(
        AppDbContext db,
        ReportStationProfile profile,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var existing = await db.ReportStationProfiles.FirstOrDefaultAsync(ct);
        if (existing == null)
        {
            profile.Id = 0;
            profile.UpdatedAt = DateTime.Now;
            db.ReportStationProfiles.Add(profile);
            return profile;
        }

        existing.CompanyName = profile.CompanyName?.Trim() ?? string.Empty;
        existing.CompanyAddress = profile.CompanyAddress?.Trim() ?? string.Empty;
        existing.CompanyContact = profile.CompanyContact?.Trim() ?? string.Empty;
        existing.LogoPath = profile.LogoPath?.Trim() ?? string.Empty;
        existing.DeviceCode = profile.DeviceCode?.Trim() ?? string.Empty;
        existing.StationCode = profile.StationCode?.Trim() ?? string.Empty;
        existing.LineCode = profile.LineCode?.Trim() ?? string.Empty;
        existing.IoModel = profile.IoModel?.Trim() ?? string.Empty;
        existing.IoSerialNumber = profile.IoSerialNumber?.Trim() ?? string.Empty;
        existing.PowerMeterModel = profile.PowerMeterModel?.Trim() ?? string.Empty;
        existing.PowerMeterSerialNumber = profile.PowerMeterSerialNumber?.Trim() ?? string.Empty;
        existing.PressureMeterModel = profile.PressureMeterModel?.Trim() ?? string.Empty;
        existing.PressureMeterSerialNumber = profile.PressureMeterSerialNumber?.Trim() ?? string.Empty;
        existing.TempHumiModel = profile.TempHumiModel?.Trim() ?? string.Empty;
        existing.TempHumiSerialNumber = profile.TempHumiSerialNumber?.Trim() ?? string.Empty;
        existing.StandardVersion = profile.StandardVersion?.Trim() ?? string.Empty;
        existing.MethodNumber = profile.MethodNumber?.Trim() ?? string.Empty;
        existing.ReportNoPrefix = ProfessionalReportService.NormalizePrefix(profile.ReportNoPrefix);
        existing.TemplateVersion = string.IsNullOrWhiteSpace(profile.TemplateVersion)
            ? ReportTemplateCatalog.CurrentVersion
            : profile.TemplateVersion.Trim();
        existing.UpdatedAt = DateTime.Now;
        return existing;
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
        // 按箱型标定档键（BoxB/BoxA）读写；兼容旧默认/电压档键，保存时统一归一到箱型键。
        string key = TestBoxes.NormalizeProfileKey(profile.ProfileKey)
                     ?? (string.IsNullOrWhiteSpace(profile.ProfileKey)
                         ? TestBoxes.BoxBProfileKey
                         : profile.ProfileKey.Trim());
        var existing = await db.CalibrationProfiles
            .FirstOrDefaultAsync(x => x.ProfileKey == key, ct);
        if (existing == null)
        {
            profile.ProfileKey = key;
            db.CalibrationProfiles.Add(profile);
            return;
        }

        profile.ProfileKey = key;
        existing.KP2 = profile.KP2;
        existing.KEta = profile.KEta;
        existing.KOpenQ = profile.KOpenQ;
        existing.KOpenCur = profile.KOpenCur;
        existing.KOpenPow = profile.KOpenPow;
        existing.KShutH = profile.KShutH;
        existing.KRpm = profile.KRpm;
        existing.StandardVoltage = profile.StandardVoltage;
        existing.HoleFactorsJson = profile.HoleFactorsJson ?? string.Empty;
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
        existing.ComZWD415 = settings.ComZWD415;
        existing.ComDwsp = settings.ComDwsp;
        existing.ComPowerSupply = settings.ComPowerSupply;
        existing.ComAcPowerSource = settings.ComAcPowerSource;
        existing.PowerSupplyProtocol = settings.PowerSupplyProtocol;
        existing.EnableStandbyProductDetection = settings.EnableStandbyProductDetection;
        existing.EnableRpmSensor = settings.EnableRpmSensor;
        existing.ComRpm = settings.ComRpm ?? string.Empty;
        existing.TestVoltage = settings.TestVoltage;
        existing.VoltageDifferenceLimitV = settings.VoltageDifferenceLimitV;
        existing.DcVoltageCompensation = settings.DcVoltageCompensation;
        existing.DcVoltageDecimalPlaces = settings.DcVoltageDecimalPlaces;
        existing.IoChannelMapJson = settings.IoChannelMapJson;
        existing.UseMockHardware = settings.UseMockHardware;
        existing.DefaultTempC = settings.DefaultTempC;
        existing.DefaultHumidityRh = settings.DefaultHumidityRh;
        existing.DefaultPressureKpa = settings.DefaultPressureKpa;
        // 环境处理策略现仅保留生产模式；旧库里的 0/2 写入时归一化，避免脏值继续留存。
        existing.EnvironmentProcessingPolicy = EnvironmentPolicy.Production;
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

    /// <summary>
    /// 补存/恢复路径：高优先级（待补存结果），不修改当前班次编号。
    /// </summary>
    public Task<ShiftStatistics> RecordTestResultAndUpdateStatsAsync(TestRecord record, CancellationToken ct = default)
        => RecordTestResultAndUpdateStatsCoreAsync(
            record,
            shiftSerialNumber: null,
            DatabaseWritePriority.High,
            "pending-record",
            ct);

    /// <summary>
    /// 主业务事务（最高优先级）：测试记录、产量统计与班次编号在同一个数据库写入锁、
    /// 同一个 DbContext、同一次 SaveChanges（同一事务）里提交。
    /// <para>
    /// <paramref name="shiftSerialNumber"/> 为 null 表示不改班次编号（补存旧记录走这条路径，
    /// 绝不能把历史记录的班次号覆盖到当前班次上）；非 null 且与当前值相同时也不产生额外更新。
    /// </para>
    /// </summary>
    public Task<ShiftStatistics> RecordTestResultAndUpdateStatsAsync(
        TestRecord record,
        string? shiftSerialNumber,
        CancellationToken ct = default)
        => RecordTestResultAndUpdateStatsCoreAsync(
            record,
            shiftSerialNumber,
            DatabaseWritePriority.Highest,
            "main-record",
            ct);

    private async Task<ShiftStatistics> RecordTestResultAndUpdateStatsCoreAsync(
        TestRecord record,
        string? shiftSerialNumber,
        DatabaseWritePriority priority,
        string operation,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(record.RecId))
            record.RecId = OnlineTestSystem.Core.Services.TestRecordId.Create();

        using var write = await DatabaseWriteScheduler.EnterAsync(priority, operation, ct);
        await using var db = await _factory.CreateDbContextAsync(ct);

        // 幂等保存：同一 RecId 已存在说明这条记录之前已经写成功（只是调用方没收到结果），
        // 直接返回当前产量，绝不能再改号插入、重复累计产量或改写当前班次编号。
        if (await db.TestRecords.AsNoTracking().AnyAsync(x => x.RecId == record.RecId, ct))
            return await db.ShiftStatistics.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ShiftStatistics();

        db.TestRecords.Add(record);

        var stats = await db.ShiftStatistics.FirstOrDefaultAsync(ct);
        if (stats == null)
        {
            stats = new ShiftStatistics();
            db.ShiftStatistics.Add(stats);
        }

        // 只在调用方明确传入新班次号且确实变化时赋值；未变化不写 SerialNumber，
        // 避免无意义的“班次号已更新”语义，也不额外产生独立保存。
        if (shiftSerialNumber != null
            && !string.Equals(stats.SerialNumber, shiftSerialNumber, StringComparison.Ordinal))
        {
            stats.SerialNumber = shiftSerialNumber;
        }

        if (string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase))
            stats.OkNum++;
        else
            stats.NgNum++;

        stats.TotalNum = stats.OkNum + stats.NgNum;
        stats.OkPercent = stats.TotalNum > 0 ? Math.Round(stats.OkNum * 100.0 / stats.TotalNum, 1) : 0;
        stats.UpdatedAt = DateTime.Now;

        // 记录、产量与班次编号在同一个 SaveChanges（同一事务）里提交，避免只落一边或多次提交。
        await db.SaveChangesAsync(ct);
        return stats;
    }

    public async Task<ShiftStatistics> ResetShiftStatisticsAsync(CancellationToken ct = default)
    {
        using var write = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Low, "statistics", ct);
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
        using var write = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Low, "statistics", ct);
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
        int maxRows = 200,
        int skipRows = 0,
        bool ngOnly = false,
        CancellationToken ct = default)
    {
        return await QueryFullRecordsPagedAsync(
            LegacyQuery(queryType, keyword, fromDate, toDate, ngOnly),
            maxRows,
            skipRows,
            ct);
    }

    public async Task<(List<TestRecord> Records, int TotalCount)> QueryRecordsPagedAsync(
        HistoryRecordQuery query,
        int maxRows = 200,
        int skipRows = 0,
        CancellationToken ct = default)
    {
        return await QueryFullRecordsPagedAsync(query, maxRows, skipRows, ct);
    }

    /// <summary>
    /// 历史列表分页查询：只投影表格显示列，不再把规格快照/采样 JSON 等大字段拉进列表。
    /// 统计与分页条件全部下推 SQL，返回全量 OK/NG 计数。
    /// </summary>
    public async Task<HistoryRecordPage> QueryRecordsPageAsync(
        HistoryRecordQuery query,
        int maxRows = 200,
        int skipRows = 0,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        int pageSize = Math.Clamp(maxRows, 1, 5000);
        int offset = Math.Max(0, skipRows);

        if (UseCompatibilityQuery(query))
        {
            var all = await LoadCompatibleRecordsAsync(db, query, null, ct);
            var compatRows = all.Skip(offset).Take(pageSize).Select(ToHistoryRow).ToList();
            return new HistoryRecordPage(compatRows, all.Count, CountOk(all), CountNg(all));
        }

        var q = BuildRecordQuery(db, query);
        var (total, ok, ng) = await CountRecordsAsync(db, query, ct);
        var rows = total == 0
            ? new List<HistoryRecordRow>()
            : await q
                .OrderByDescending(x => x.AddTime)
                .ThenByDescending(x => x.RecId)
                .Skip(offset)
                .Take(pageSize)
                .Select(HistoryRowProjection)
                .ToListAsync(ct);

        return new HistoryRecordPage(rows, total, ok, ng);
    }

    /// <summary>
    /// 游标分页（历史列表「加载更多」）：按 (AddTime DESC, RecId DESC) 取游标之后的一页，
    /// 使用 (AddTime, RecId) 复合索引且不执行 OFFSET 跳过与全量统计。
    /// 同一时间戳按 RecId 严格比较，保证相同时间戳记录不重复也不遗漏；
    /// 多取 1 行判断是否还有下一页，避免额外 COUNT。
    /// </summary>
    public async Task<HistoryRecordSlice> QueryRecordsPageAfterAsync(
        HistoryRecordQuery query,
        HistoryRecordCursor? cursor,
        int maxRows = 200,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        int pageSize = Math.Clamp(maxRows, 1, 5000);
        if (UseCompatibilityQuery(query))
        {
            var all = await LoadCompatibleRecordsAsync(db, query, null, ct);
            if (cursor is { } compatCursor)
            {
                DateTime t = compatCursor.AddTime;
                string id = compatCursor.RecId;
                all = all.Where(x => x.AddTime < t
                                     || (x.AddTime == t && string.CompareOrdinal(x.RecId, id) < 0)).ToList();
            }
            var taken = all.Take(pageSize + 1).ToList();
            bool compatMore = taken.Count > pageSize;
            if (compatMore) taken.RemoveAt(taken.Count - 1);
            HistoryRecordCursor? compatNext = compatMore && taken.Count > 0
                ? new HistoryRecordCursor(taken[^1].AddTime, taken[^1].RecId)
                : null;
            return new HistoryRecordSlice(taken.Select(ToHistoryRow).ToList(), compatMore, compatNext);
        }

        var q = BuildRecordQuery(db, query);
        if (cursor is { } c)
        {
            DateTime cursorTime = c.AddTime;
            string cursorId = c.RecId;
            q = q.Where(x => x.AddTime < cursorTime
                || (x.AddTime == cursorTime && string.Compare(x.RecId, cursorId) < 0));
        }

        var rows = await q
            .OrderByDescending(x => x.AddTime)
            .ThenByDescending(x => x.RecId)
            .Take(pageSize + 1)
            .Select(HistoryRowProjection)
            .ToListAsync(ct);

        bool hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        HistoryRecordCursor? next = hasMore && rows.Count > 0
            ? new HistoryRecordCursor(rows[^1].AddTime, rows[^1].RecId)
            : null;
        return new HistoryRecordSlice(rows, hasMore, next);
    }

    /// <summary>兼容旧调用：需要完整记录的分页查询（最近记录摘要等）。</summary>
    public async Task<(List<TestRecord> Records, int TotalCount)> QueryFullRecordsPagedAsync(
        HistoryRecordQuery query,
        int maxRows = 200,
        int skipRows = 0,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        int pageSize = Math.Clamp(maxRows, 1, 5000);
        int offset = Math.Max(0, skipRows);

        if (UseCompatibilityQuery(query))
        {
            var all = await LoadCompatibleRecordsAsync(db, query, null, ct);
            return (all.Skip(offset).Take(pageSize).ToList(), all.Count);
        }

        var q = BuildRecordQuery(db, query);
        var (total, _, _) = await CountRecordsAsync(db, query, ct);
        var rows = total == 0
            ? new List<TestRecord>()
            : await q
                .OrderByDescending(x => x.AddTime)
                .ThenByDescending(x => x.RecId)
                .Skip(offset)
                .Take(pageSize)
                .ToListAsync(ct);
        return (rows, total);
    }

    /// <summary>打开详情/打印时按记录号加载完整记录（含规格快照等大字段）。</summary>
    public async Task<TestRecord?> GetRecordByRecIdAsync(string recId, CancellationToken ct = default)
    {
        string id = (recId ?? string.Empty).Trim();
        if (id.Length == 0) return null;
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.TestRecords.AsNoTracking().FirstOrDefaultAsync(x => x.RecId == id, ct);
    }

    /// <summary>导出当前可见行时按记录号批量取回完整记录（分段避免 SQLite 参数上限）。</summary>
    public async Task<Dictionary<string, TestRecord>> GetRecordsByRecIdsAsync(
        IReadOnlyCollection<string> recIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<string, TestRecord>(StringComparer.Ordinal);
        if (recIds == null || recIds.Count == 0) return result;

        var ids = recIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0) return result;

        await using var db = await _factory.CreateDbContextAsync(ct);
        const int chunkSize = 400;
        for (int offset = 0; offset < ids.Count; offset += chunkSize)
        {
            var chunk = ids.GetRange(offset, Math.Min(chunkSize, ids.Count - offset));
            var rows = await db.TestRecords.AsNoTracking()
                .Where(x => chunk.Contains(x.RecId))
                .ToListAsync(ct);
            foreach (var row in rows)
                result[row.RecId] = row;
        }
        return result;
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
        if (UseCompatibilityQuery(query))
            return await LoadCompatibleRecordsAsync(db, query, null, ct);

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
        if (UseCompatibilityQuery(query))
        {
            var all = await LoadCompatibleRecordsAsync(db, query, null, ct);
            return (all.Count, CountOk(all), CountNg(all));
        }
        return await CountRecordsAsync(db, query, ct);
    }

    /// <summary>
    /// 导出开始时冻结 SQLite 行号上界：后续只读取 rowid ≤ 该值的记录。
    /// 导出期间新写入的记录（包括补存的旧时间记录）不会进入本批次导出，避免流式游标分页重复或遗漏。
    /// </summary>
    public async Task<long> GetMaxRowIdAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Database
            .SqlQueryRaw<long>("SELECT COALESCE(MAX(\"rowid\"), 0) AS \"Value\" FROM \"testrecord\"")
            .SingleAsync(ct);
    }

    /// <summary>冻结范围（rowid ≤ maxRowId）内的全量统计，用于导出进度总数与阈值判断。</summary>
    public async Task<(int Total, int Ok, int Ng)> GetFrozenRecordCountsAsync(
        HistoryRecordQuery query,
        long maxRowId,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        if (UseCompatibilityQuery(query))
        {
            var all = await LoadCompatibleRecordsAsync(db, query, maxRowId, ct);
            return (all.Count, CountOk(all), CountNg(all));
        }
        return await CountRecordsAsync(db, query, ct, maxRowId);
    }

    /// <summary>
    /// 冻结导出范围内的标准分布：只投影去重后的规格快照 JSON（配方版本数量有限），
    /// 不加载完整记录，用于决定流式工作簿创建 IEC / ASTM / 混合工作表。
    /// </summary>
    public async Task<ExportStandardScope> GetExportStandardScopeAsync(
        HistoryRecordQuery query,
        long maxRowId,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        List<string> snapshots;
        if (UseCompatibilityQuery(query))
        {
            var all = await LoadCompatibleRecordsAsync(db, query, maxRowId, ct);
            snapshots = all.Select(x => x.SpecSnapshotJson).Distinct().ToList();
        }
        else
        {
            snapshots = await BuildFrozenRecordQuery(db, query, maxRowId)
                .Select(x => x.SpecSnapshotJson)
                .Distinct()
                .ToListAsync(ct);
        }

        bool hasUs = false;
        bool hasMetric = false;
        foreach (string? json in snapshots)
        {
            var snapshot = SpecSnapshot.TryParse(json);
            var standard = TestStandardCatalog.Parse(snapshot?.Standard);
            if (standard == TestStandard.US) hasUs = true;
            else hasMetric = true;
            if (hasUs && hasMetric) break;
        }

        if (!hasUs && !hasMetric) hasMetric = true;
        return new ExportStandardScope(hasMetric, hasUs);
    }

    /// <summary>为流式导出创建分批读取器（复用当前仓储的数据库连接工厂）。</summary>
    public ExportBatchReader CreateExportBatchReader() => new(_factory, _backfillState);

    internal static IQueryable<TestRecord> BuildFrozenRecordQuery(
        AppDbContext db,
        HistoryRecordQuery query,
        long maxRowId)
        => BuildRecordQuery(BuildFrozenSource(db, maxRowId), query, includeDerived: true);

    internal static IQueryable<TestRecord> BuildFrozenRecordQuery(
        AppDbContext db,
        HistoryRecordQuery query,
        long maxRowId,
        bool includeDerived)
        => BuildRecordQuery(BuildFrozenSource(db, maxRowId), query, includeDerived);

    internal static IQueryable<TestRecord> BuildFrozenSource(AppDbContext db, long maxRowId)
        => db.TestRecords
            .FromSqlInterpolated($"SELECT * FROM \"testrecord\" WHERE \"rowid\" <= {maxRowId}")
            .AsNoTracking();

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

    internal static IQueryable<TestRecord> BuildRecordQuery(
        AppDbContext db,
        HistoryRecordQuery query)
        => BuildRecordQuery(db.TestRecords.AsNoTracking(), query, includeDerived: true);

    internal static IQueryable<TestRecord> BuildRecordQuery(
        IQueryable<TestRecord> source,
        HistoryRecordQuery query)
        => BuildRecordQuery(source, query, includeDerived: true);

    internal static IQueryable<TestRecord> BuildRecordQuery(
        IQueryable<TestRecord> source,
        HistoryRecordQuery query,
        bool includeDerived)
    {
        IQueryable<TestRecord> q = source;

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
        if (includeDerived)
        {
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
        }
        return q;
    }

    // ── 历史索引回填未完成时的兼容查询路径 ───────────────────────────────
    // 未回填行的派生列为 NULL，直接按派生列过滤会漏掉它们。回填未完成且
    // 查询带测量项/规格版本条件时，SQL 只下推其余条件，再按记录内容在内存中
    // 计算派生列并过滤，保证与新旧回填状态无关的正确结果；回填完成后自动走 SQL 路径。

    private bool UseCompatibilityQuery(HistoryRecordQuery query)
        => _backfillState is { IsComplete: false } && HasDerivedFilter(query);

    internal static bool HasDerivedFilter(HistoryRecordQuery query)
        => !string.IsNullOrWhiteSpace(query.ItemKey)
           || !string.IsNullOrWhiteSpace(query.SpecVersionKey);

    internal static bool MatchesDerivedFilter(TestRecord record, HistoryRecordQuery query)
    {
        TestRecordItemIndex.ApplyTo(record);
        if (!string.IsNullOrWhiteSpace(query.SpecVersionKey)
            && !string.Equals(record.SpecVersionKey, query.SpecVersionKey, StringComparison.Ordinal))
            return false;
        if (!string.IsNullOrWhiteSpace(query.ItemKey))
        {
            if (string.Equals(query.ItemKey, QualityStatisticsKeys.UnknownReason, StringComparison.Ordinal))
                return string.Equals(record.TestValue, "NG", StringComparison.OrdinalIgnoreCase)
                       && ((record.NgItemMask ?? 0) == 0);
            int bit = TestRecordItemIndex.BitOf(query.ItemKey);
            if (bit == 0) return false;
            int mask = query.ItemMustBeNg ? record.NgItemMask ?? 0 : record.MeasuredItemMask ?? 0;
            if ((mask & bit) == 0) return false;
        }
        return true;
    }

    private static async Task<List<TestRecord>> LoadCompatibleRecordsAsync(
        AppDbContext db,
        HistoryRecordQuery query,
        long? maxRowId,
        CancellationToken ct)
    {
        IQueryable<TestRecord> source = maxRowId.HasValue
            ? BuildFrozenSource(db, maxRowId.Value)
            : db.TestRecords.AsNoTracking();
        var list = await BuildRecordQuery(source, query, includeDerived: false)
            .OrderByDescending(x => x.AddTime)
            .ThenByDescending(x => x.RecId)
            .ToListAsync(ct);
        list.RemoveAll(r => !MatchesDerivedFilter(r, query));
        return list;
    }

    private static int CountOk(IEnumerable<TestRecord> records)
        => records.Count(x => string.Equals(x.TestValue, "OK", StringComparison.OrdinalIgnoreCase));

    private static int CountNg(IEnumerable<TestRecord> records)
        => records.Count(x => string.Equals(x.TestValue, "NG", StringComparison.OrdinalIgnoreCase));

    private static HistoryRecordRow ToHistoryRow(TestRecord x) => new()
    {
        RecId = x.RecId,
        Sn = x.Sn,
        ModelName = x.ModelName,
        AddTime = x.AddTime,
        TestValue = x.TestValue,
        LineNum = x.LineNum,
        TestOpenPower = x.TestOpenPower,
        TestOpenCurrent = x.TestOpenCurrent,
        TestQ = x.TestQ,
        TestP2 = x.TestP2,
        TestEta = x.TestEta,
        TestVacuum = x.TestVacuum,
        TestCur1 = x.TestCur1,
        TestPow1 = x.TestPow1,
        TestQ1 = x.TestQ1,
        TestVacuum1 = x.TestVacuum1,
        Unit = x.Unit
    };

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
    /// 一次查询同时拿到总数与 OK/NG 计数：直接聚合 SUM(CASE WHEN ...) 只扫一遍覆盖索引，
    /// 避免 EF 的 GroupBy 常量键生成临时 B-Tree（百万级会多耗一倍时间）。
    /// 过滤条件与 <see cref="BuildRecordQuery"/> 完全一致；TestValue 列 COLLATE NOCASE 保持大小写兼容。
    /// </summary>
    private static async Task<(int Total, int Ok, int Ng)> CountRecordsAsync(
        AppDbContext db,
        HistoryRecordQuery query,
        CancellationToken ct,
        long? maxRowId = null)
    {
        var sql = new System.Text.StringBuilder(
            "SELECT COUNT(*) AS \"Total\", " +
            "COALESCE(SUM(CASE WHEN \"TestValue\" = 'OK' THEN 1 ELSE 0 END), 0) AS \"Ok\", " +
            "COALESCE(SUM(CASE WHEN \"TestValue\" = 'NG' THEN 1 ELSE 0 END), 0) AS \"Ng\" " +
            "FROM \"testrecord\" WHERE 1 = 1");
        var args = new List<object>();

        void Add(string condition)
        {
            sql.Append(" AND ").Append(condition);
        }

        string Placeholder(object value)
        {
            args.Add(value);
            return "{" + (args.Count - 1) + "}";
        }

        if (maxRowId.HasValue)
            Add($"\"rowid\" <= {Placeholder(maxRowId.Value)}");

        string term = query.Keyword?.Trim() ?? string.Empty;
        switch (query.QueryType)
        {
            case HistoryQueryType.ByRecId when !string.IsNullOrEmpty(term):
                Add($"\"RecId\" = {Placeholder(term)}");
                break;
            case HistoryQueryType.BySn when !string.IsNullOrEmpty(term):
                Add($"\"Sn\" LIKE {Placeholder(PrefixLikePattern(term))} ESCAPE '\\'");
                break;
            case HistoryQueryType.ByModelName when !string.IsNullOrEmpty(term):
                Add($"\"ModelName\" LIKE {Placeholder(PrefixLikePattern(term))} ESCAPE '\\'");
                break;
        }

        if (!string.IsNullOrWhiteSpace(query.ModelName))
            Add($"\"ModelName\" = {Placeholder(query.ModelName.Trim())}");
        if (query.LineNum.HasValue)
            Add($"\"LineNum\" = {Placeholder(query.LineNum.Value)}");
        if (query.FromInclusive.HasValue)
            Add($"\"AddTime\" >= {Placeholder(query.FromInclusive.Value)}");
        if (query.ToExclusive.HasValue)
            Add($"\"AddTime\" < {Placeholder(query.ToExclusive.Value)}");
        if (!string.IsNullOrWhiteSpace(query.Result))
            Add($"\"TestValue\" = {Placeholder(query.Result.Trim())}");
        if (!string.IsNullOrWhiteSpace(query.Standard))
            Add($"\"Standard\" = {Placeholder(query.Standard.Trim())}");
        if (!string.IsNullOrWhiteSpace(query.RecId))
            Add($"\"RecId\" = {Placeholder(query.RecId.Trim())}");
        if (!string.IsNullOrWhiteSpace(query.SpecVersionKey))
            Add($"\"SpecVersionKey\" = {Placeholder(query.SpecVersionKey)}");
        if (!string.IsNullOrWhiteSpace(query.ItemKey))
        {
            if (string.Equals(query.ItemKey, QualityStatisticsKeys.UnknownReason, StringComparison.Ordinal))
            {
                Add("\"TestValue\" = 'NG' AND COALESCE(\"NgItemMask\", 0) = 0");
            }
            else
            {
                int bit = TestRecordItemIndex.BitOf(query.ItemKey);
                if (bit == 0) return (0, 0, 0);
                string column = query.ItemMustBeNg ? "NgItemMask" : "MeasuredItemMask";
                Add($"(COALESCE(\"{column}\", 0) & {bit}) != 0");
            }
        }

        var row = await db.Database
            .SqlQueryRaw<HistoryRecordCountRow>(sql.ToString(), args.ToArray())
            .FirstOrDefaultAsync(ct);
        return row == null ? (0, 0, 0) : (row.Total, row.Ok, row.Ng);
    }

    // ── 原始采样数据（TestRun / TestStepRecord / TestSample / TestEvent / 计算与设备快照）──

    private static readonly ConcurrentDictionary<Type, EntityRowPlan> RowInsertPlans = new();

    private sealed class EntityRowPlan
    {
        public required string Sql { get; init; }
        public required string[] ParameterNames { get; init; }
        public required Func<object, object?>[] Getters { get; init; }
        public required ValueConverter?[] Converters { get; init; }
    }

    /// <summary>
    /// 保存一次测试的原始运行数据。按 RecId 幂等：已存在则直接返回，不重复插入。
    /// <para>
    /// 统计摘要、外键回填与采样值展平都在写锁外完成；持锁后只做一次事务内的预编译批量写入。
    /// 采样明细属于中优先级（主记录等待时暂缓启动），且单次事务必须短小——
    /// 调度器无法抢占已经开始的事务。
    /// </para>
    /// </summary>
    public async Task SaveTestRunAsync(TestRunData data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Run);
        if (string.IsNullOrWhiteSpace(data.Run.RecId))
            throw new ArgumentException("TestRun.RecId is required.", nameof(data));

        // ── 写锁外准备（纯内存计算）────────────────────────────────────────
        data.Run.CreatedAt = data.Run.CreatedAt == default ? DateTime.Now : data.Run.CreatedAt;
        data.Run.SampleCount = data.Samples.Count;
        data.Run.AbnormalSampleCount = data.Samples.Count(x =>
            !string.Equals(x.Quality, "Ok", StringComparison.OrdinalIgnoreCase));
        data.Run.StepCount = data.Steps.Count;

        string recId = data.Run.RecId;
        foreach (var step in data.Steps)
            step.RunRecId = recId;
        foreach (var sample in data.Samples)
            sample.RunRecId = recId;
        foreach (var ev in data.Events)
            ev.RunRecId = recId;
        if (data.Calculation != null)
            data.Calculation.RunRecId = recId;
        if (data.Device != null)
            data.Device.RunRecId = recId;

        PreparedSampleBatch preparedSamples = TestSampleBatchWriter.Prepare(data.Samples);

        using var write = await DatabaseWriteScheduler.EnterAsync(
            DatabaseWritePriority.Medium, "raw-data", ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        TestSampleBatchWriter.ValidateSchema(db.Model);

        if (await db.TestRuns.AsNoTracking().AnyAsync(x => x.RecId == recId, ct))
            return;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var connection = db.Database.GetDbConnection();
        var tx = transaction.GetDbTransaction();

        await InsertRowsAsync(db, connection, tx, new[] { data.Run }, ct);
        await InsertRowsAsync(db, connection, tx, data.Steps, ct);
        await TestSampleBatchWriter.WriteAsync(connection, tx, preparedSamples, ct);
        await InsertRowsAsync(db, connection, tx, data.Events, ct);
        if (data.Calculation != null)
            await InsertRowsAsync(db, connection, tx, new[] { data.Calculation }, ct);
        if (data.Device != null)
            await InsertRowsAsync(db, connection, tx, new[] { data.Device }, ct);

        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// 生成并预编译一条单行 INSERT，复用同一个连接/事务逐行执行。
    /// 实体表名、列名、列序与属性读取委托按实体类型缓存一次（编译表达式），
    /// 后续插入不再做反射；只跳过数据库生成的整型主键。新增列在首次构型时自动纳入。
    /// </summary>
    private static EntityRowPlan BuildRowPlan<TEntity>(AppDbContext db)
        where TEntity : class
    {
        var entityType = db.Model.FindEntityType(typeof(TEntity))
            ?? throw new InvalidOperationException($"Entity type {typeof(TEntity).Name} is not configured in the model.");
        string table = entityType.GetTableName()
            ?? throw new InvalidOperationException($"Entity type {typeof(TEntity).Name} has no table mapping.");

        var properties = entityType.GetProperties()
            .Where(p => p.PropertyInfo != null && !IsStoreGeneratedKey(p))
            .ToList();

        var getters = new Func<object, object?>[properties.Count];
        var converters = new ValueConverter?[properties.Count];
        var parameterNames = new string[properties.Count];
        var parameter = Expression.Parameter(typeof(object), "row");
        Expression typed = Expression.Convert(parameter, typeof(TEntity));
        for (int i = 0; i < properties.Count; i++)
        {
            IProperty property = properties[i];
            Expression access = Expression.Property(typed, property.PropertyInfo!);
            Expression boxed = Expression.Convert(access, typeof(object));
            getters[i] = Expression.Lambda<Func<object, object?>>(boxed, parameter).Compile();
            converters[i] = property.GetValueConverter();
            parameterNames[i] = "$p" + i.ToString(CultureInfo.InvariantCulture);
        }

        string columns = string.Join(", ", properties.Select(p => $"\"{p.GetColumnName()}\""));
        string sql = properties.Count == 0
            ? string.Empty
            : $"INSERT INTO \"{table}\" ({columns}) VALUES ({string.Join(", ", parameterNames)})";
        return new EntityRowPlan
        {
            Sql = sql,
            ParameterNames = parameterNames,
            Getters = getters,
            Converters = converters
        };
    }

    private static async Task InsertRowsAsync<TEntity>(
        AppDbContext db, DbConnection connection, DbTransaction transaction,
        IEnumerable<TEntity> rows, CancellationToken ct)
        where TEntity : class
    {
        EntityRowPlan plan = RowInsertPlans.GetOrAdd(typeof(TEntity), _ => BuildRowPlan<TEntity>(db));
        if (plan.ParameterNames.Length == 0) return;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = plan.Sql;

        var parameters = new DbParameter[plan.ParameterNames.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = plan.ParameterNames[i];
            command.Parameters.Add(parameter);
            parameters[i] = parameter;
        }
        await command.PrepareAsync(ct);

        foreach (TEntity row in rows)
        {
            ct.ThrowIfCancellationRequested();
            object boxed = row;
            for (int i = 0; i < parameters.Length; i++)
            {
                object? value = plan.Getters[i](boxed);
                if (value != null)
                {
                    if (plan.Converters[i] is { } converter)
                        value = converter.ConvertToProvider(value);
                    if (value is Enum)
                        value = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                }
                parameters[i].Value = value ?? DBNull.Value;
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
