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
        return await db.VacuumSettings.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<VacuumModelSetting> GetActiveModelAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var settings = await db.RuntimeSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings != null)
        {
            var found = await db.VacuumSettings.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ModelName == settings.ActiveModelName, ct);
            if (found != null) return found;
        }
        return await db.VacuumSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new VacuumModelSetting();
    }

    public async Task SaveOrUpdateModelAsync(VacuumModelSetting model, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var existing = await db.VacuumSettings.FirstOrDefaultAsync(x => x.ModelName == model.ModelName, ct);
        if (existing == null)
        {
            model.AddTime = DateTime.Now;
            db.VacuumSettings.Add(model);
        }
        else
        {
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
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteModelAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var item = await db.VacuumSettings.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (item == null) return false;
        string deletedName = item.ModelName;
        db.VacuumSettings.Remove(item);
        await db.SaveChangesAsync(ct);

        var runtime = await db.RuntimeSettings.FirstOrDefaultAsync(ct);
        if (runtime != null && string.Equals(runtime.ActiveModelName, deletedName, StringComparison.OrdinalIgnoreCase))
        {
            var fallback = await db.VacuumSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (fallback != null)
            {
                runtime.ActiveModelName = fallback.ModelName;
                await db.SaveChangesAsync(ct);
            }
        }
        return true;
    }

    public async Task<(CalibrationProfile Amend3a, CalibrationProfile Amend3b)> GetCalibrationProfilesAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var a = await db.CalibrationProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileKey == "Amend3a", ct)
                ?? new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 223 };
        var b = await db.CalibrationProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileKey == "Amend3b", ct)
                ?? new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 222 };
        return (a, b);
    }

    public async Task SaveCalibrationProfileAsync(CalibrationProfile profile, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var existing = await db.CalibrationProfiles.FirstOrDefaultAsync(x => x.ProfileKey == profile.ProfileKey, ct);
        if (existing == null)
        {
            db.CalibrationProfiles.Add(profile);
        }
        else
        {
            existing.KP2 = profile.KP2;
            existing.KEta = profile.KEta;
            existing.KOpenQ = profile.KOpenQ;
            existing.KOpenCur = profile.KOpenCur;
            existing.KOpenPow = profile.KOpenPow;
            existing.KShutH = profile.KShutH;
            existing.KRpm = profile.KRpm;
            existing.StandardVoltage = profile.StandardVoltage;
        }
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
        var existing = await db.RuntimeSettings.FirstOrDefaultAsync(ct);
        if (existing == null)
        {
            db.RuntimeSettings.Add(settings);
        }
        else
        {
            existing.ActiveModelName = settings.ActiveModelName;
            existing.EnableOpenTest = settings.EnableOpenTest;
            existing.EnableEta1Test = settings.EnableEta1Test;
            existing.EnableEta2Test = settings.EnableEta2Test;
            existing.EnableEta3Test = settings.EnableEta3Test;
            existing.EnableVacTest = settings.EnableVacTest;
            existing.Com4I4D = settings.Com4I4D;
            existing.Com218A = settings.Com218A;
            existing.Com871XC = settings.Com871XC;
            existing.ComDwsp = settings.ComDwsp;
            existing.UseMockHardware = settings.UseMockHardware;
            existing.EnableTempHumiSensor = settings.EnableTempHumiSensor;
            existing.DefaultTempC = settings.DefaultTempC;
            existing.DefaultHumidityRh = settings.DefaultHumidityRh;
            existing.DefaultPressureKpa = settings.DefaultPressureKpa;
            existing.LegacyDivideMaxHBy3 = settings.LegacyDivideMaxHBy3;
            existing.DcVoltageThreshold = settings.DcVoltageThreshold;
            existing.DcSeriesMultiplier = settings.DcSeriesMultiplier;
            existing.Language = settings.Language;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<ShiftStatistics> GetShiftStatisticsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.ShiftStatistics.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ShiftStatistics();
    }

    public async Task<ShiftStatistics> RecordTestResultAndUpdateStatsAsync(TestRecord record, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);

        // 防止同一秒连续保存时 RecId 主键冲突
        if (await db.TestRecords.AnyAsync(x => x.RecId == record.RecId, ct))
        {
            record.RecId = DateTime.Now.ToString("yyyyMMddHHmmssfff");
        }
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

        await db.SaveChangesAsync(ct);
        return stats;
    }

    public async Task<ShiftStatistics> ResetShiftStatisticsAsync(CancellationToken ct = default)
    {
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

    public async Task SaveShiftUseSnAsync(bool useSn, string? serialNumber = null, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var stats = await db.ShiftStatistics.FirstOrDefaultAsync(ct);
        if (stats == null)
        {
            stats = new ShiftStatistics();
            db.ShiftStatistics.Add(stats);
        }
        stats.UseSn = useSn;
        if (serialNumber != null) stats.SerialNumber = serialNumber;
        stats.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync(ct);
    }

    public async Task<(List<TestRecord> Records, int TotalCount)> QueryRecordsPagedAsync(
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate,
        int maxRows = 1000,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var q = BuildRecordQuery(db, queryType, keyword, fromDate, toDate);
        int total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.AddTime).Take(maxRows).ToListAsync(ct);
        return (rows, total);
    }

    public async Task<List<TestRecord>> QueryRecordsAsync(
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await BuildRecordQuery(db, queryType, keyword, fromDate, toDate)
            .OrderByDescending(x => x.AddTime)
            .ToListAsync(ct);
    }

    private static IQueryable<TestRecord> BuildRecordQuery(
        AppDbContext db,
        HistoryQueryType queryType,
        string? keyword,
        DateTime? fromDate,
        DateTime? toDate)
    {
        IQueryable<TestRecord> q = db.TestRecords.AsNoTracking();

        // 字段条件与时间条件相互独立、可叠加（原 ByTimeRange 互斥分支导致"填了关键字却查全部"）。
        var term = keyword?.Trim() ?? string.Empty;
        switch (queryType)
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

        if (fromDate.HasValue)
        {
            var from = fromDate.Value.Date;
            q = q.Where(x => x.AddTime >= from);
        }
        if (toDate.HasValue)
        {
            var to = toDate.Value.Date.AddDays(1);
            q = q.Where(x => x.AddTime < to);
        }
        return q;
    }
}
