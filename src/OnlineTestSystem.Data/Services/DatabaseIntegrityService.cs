using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>完整性检查结果。IntegrityCheck 为 "ok" 才代表页级结构完好。</summary>
public sealed record DatabaseIntegrityCheckResult(
    bool Success,
    string IntegrityCheck,
    int ForeignKeyViolations,
    long TestRecordCount,
    long AuditEntryCount,
    long QualityAlertCount,
    long DeviceEventCount,
    string? Error)
{
    public bool IntegrityOk => string.Equals(IntegrityCheck, "ok", StringComparison.OrdinalIgnoreCase);
}

/// <summary>数据库维护中心需要的核心计数与增长信息。</summary>
public sealed record DatabaseMetrics(
    long TotalRecords,
    long TodayNewRecords,
    long Last30DaysRecords,
    DateTime? OldestRecordTime,
    DateTime? LatestRecordTime);

/// <summary>
/// 生产库完整性检查：PRAGMA integrity_check + foreign_key_check + 关键业务表计数。
/// 与恢复演练（副本校验）互补：这里检查的是当前正在用的生产库。
/// </summary>
public sealed class DatabaseIntegrityService
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public DatabaseIntegrityService(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<DatabaseIntegrityCheckResult> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            await db.Database.OpenConnectionAsync(ct);

            string? integrity;
            int foreignKeyViolations = 0;
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "PRAGMA integrity_check;";
                integrity = Convert.ToString(await command.ExecuteScalarAsync(ct));
            }

            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) foreignKeyViolations++;
            }

            long records = await db.TestRecords.LongCountAsync(ct);
            long audits = await db.AuditEntries.LongCountAsync(ct);
            long alerts = await db.QualityAlerts.LongCountAsync(ct);
            long events = await db.DeviceEvents.LongCountAsync(ct);

            await db.Database.CloseConnectionAsync();
            return new DatabaseIntegrityCheckResult(
                true, integrity ?? "(null)", foreignKeyViolations, records, audits, alerts, events, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DatabaseIntegrityCheckResult(false, "error", 0, 0, 0, 0, 0, ex.Message);
        }
    }

    /// <summary>维护中心指标：总数、今日新增、近 30 天记录数（用于增长估算）。</summary>
    public async Task<DatabaseMetrics> GetMetricsAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        DateTime today = DateTime.Today;
        DateTime last30Start = today.AddDays(-29);

        long total = await db.TestRecords.LongCountAsync(ct);
        long todayNew = await db.TestRecords
            .Where(x => x.AddTime >= today)
            .LongCountAsync(ct);
        long last30Count = await db.TestRecords
            .Where(x => x.AddTime >= last30Start)
            .LongCountAsync(ct);

        DateTime? oldest = await db.TestRecords.AsNoTracking()
            .OrderBy(x => x.AddTime)
            .Select(x => (DateTime?)x.AddTime)
            .FirstOrDefaultAsync(ct);
        DateTime? latest = await db.TestRecords.AsNoTracking()
            .OrderByDescending(x => x.AddTime)
            .Select(x => (DateTime?)x.AddTime)
            .FirstOrDefaultAsync(ct);

        return new DatabaseMetrics(total, todayNew, last30Count, oldest, latest);
    }
}