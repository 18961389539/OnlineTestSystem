using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(AppDbContext db, CancellationToken ct = default)
    {
        await EnsureMigrationsHistoryBaselineIfEnsureCreatedAsync(db, ct);

        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
        {
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            await db.Database.EnsureCreatedAsync(ct);
        }

        // 启用 SQLite WAL 模式和忙等待超时，提升工控机断电可靠性
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;", ct);

        if (!await db.Passwords.AnyAsync(ct))
        {
            db.Passwords.Add(new AppPassword
            {
                PasswordValue = OnlineTestSystem.Core.Services.PasswordHasher.Hash("123456"),
                UpdatedAt = DateTime.Now
            });
        }
        else
        {
            // 自动将历史明文密码平滑升级为 PBKDF2 哈希
            var existingPasswords = await db.Passwords.ToListAsync(ct);
            foreach (var p in existingPasswords)
            {
                if (!OnlineTestSystem.Core.Services.PasswordHasher.IsHashed(p.PasswordValue))
                {
                    p.PasswordValue = OnlineTestSystem.Core.Services.PasswordHasher.Hash(p.PasswordValue);
                    p.UpdatedAt = DateTime.Now;
                }
            }
        }

        if (!await db.VacuumSettings.AnyAsync(ct))
        {
            db.VacuumSettings.AddRange(
                new VacuumModelSetting
                {
                    ModelName = "C3003-B2",
                    LineNum = 1,
                    OpenPowerHi = 1200,
                    OpenPowerLo = 0,
                    QHi = 100,
                    QLo = 0,
                    EfficHi = 90,
                    EfficLo = 1,
                    P2Hi = 1000,
                    P2Lo = 0,
                    VacuumHi = 50,
                    VacuumLo = 0,
                    P3Hi = 0,
                    P3Lo = 0,
                    OpenCurHi = 10,
                    OpenCurLo = 0,
                    QTime = 10,
                    EtaTime = 10,
                    EtaTime2 = 10,
                    EtaTime3 = 10,
                    VacTime = 10,
                    PHosize = 19,
                    PHosize2 = 16,
                    PHosize3 = 23,
                    RotateVol = 21.6,
                    OpenHosize = 50,
                    UnitIsLiterPerSec = true,
                    NgTime = 2,
                    AddTime = DateTime.Now
                },
                new VacuumModelSetting
                {
                    ModelName = "C3003-B3",
                    LineNum = 1,
                    OpenPowerHi = 800,
                    OpenPowerLo = 0,
                    QHi = 100,
                    QLo = 0,
                    EfficHi = 90,
                    EfficLo = 1,
                    P2Hi = 900,
                    P2Lo = 0,
                    VacuumHi = 50,
                    VacuumLo = 0,
                    P3Hi = 0,
                    P3Lo = 0,
                    OpenCurHi = 10,
                    OpenCurLo = 0,
                    QTime = 10,
                    EtaTime = 10,
                    EtaTime2 = 10,
                    EtaTime3 = 10,
                    VacTime = 10,
                    PHosize = 19,
                    PHosize2 = 16,
                    PHosize3 = 23,
                    RotateVol = 220,
                    OpenHosize = 50,
                    // Dump20241201.sql 中 C3003-B3 的 Unit=0（m3/min）；
                    // 注意 SetPara.ini 的 QUNIT.UNIT=-1（L/s）与此不一致，VB6 运行期以 ini 为准。
                    UnitIsLiterPerSec = false,
                    NgTime = 2,
                    AddTime = DateTime.Now
                });
        }

        if (!await db.CalibrationProfiles.AnyAsync(ct))
        {
            db.CalibrationProfiles.AddRange(
                new CalibrationProfile
                {
                    ProfileKey = "Amend3a",
                    KP2 = 1.06,
                    KEta = 1.08,
                    KOpenQ = 1.043,
                    KOpenCur = 1.0,
                    KOpenPow = 1.0,
                    KShutH = 1.03,
                    KRpm = 1.0,
                    StandardVoltage = 223
                },
                new CalibrationProfile
                {
                    ProfileKey = "Amend3b",
                    KP2 = 1.0,
                    KEta = 1.0,
                    KOpenQ = 1.0,
                    KOpenCur = 1.0,
                    KOpenPow = 1.0,
                    KShutH = 1.0,
                    KRpm = 1.0,
                    StandardVoltage = 222
                });
        }

        if (!await db.ShiftStatistics.AnyAsync(ct))
        {
            db.ShiftStatistics.Add(new ShiftStatistics
            {
                SerialNumber = "0",
                TotalNum = 0,
                OkNum = 0,
                NgNum = 0,
                OkPercent = 0,
                UseSn = false,
                UpdatedAt = DateTime.Now
            });
        }

        if (!await db.RuntimeSettings.AnyAsync(ct))
        {
            db.RuntimeSettings.Add(new AppRuntimeSettings
            {
                ActiveModelName = "C3003-B3",
                EnableOpenTest = true,
                EnableEta1Test = false,
                EnableEta2Test = false,
                EnableEta3Test = false,
                EnableVacTest = true,
                Com4I4D = "COM1",
                Com871XC = "COM2",
                Com218A = "COM3",
                ComDwsp = "COM4",
                UseMockHardware = false,
                EnableTempHumiSensor = false,
                LegacyDivideMaxHBy3 = true,
                Language = "en-US"
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task EnsureMigrationsHistoryBaselineIfEnsureCreatedAsync(AppDbContext db, CancellationToken ct)
    {
        var initialMigration = db.Database.GetMigrations().FirstOrDefault();
        if (string.IsNullOrEmpty(initialMigration)) return;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='password') AS HasSchema,
                (SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory') AS HasHistory;
            """;

        await using var reader = await checkCmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return;
        bool hasSchema = reader.GetInt64(0) > 0;
        bool hasHistory = reader.GetInt64(1) > 0;
        await reader.CloseAsync();

        if (hasSchema && !hasHistory)
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);",
                ct);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({0}, {1});",
                new object[] { initialMigration, "8.0.11" },
                ct);
        }
    }
}
