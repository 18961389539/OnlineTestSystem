using System.Reflection;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public static class DatabaseInitializer
{
    /// <summary>
    /// 初始化数据库：补迁移/建表、补齐种子配置与索引。
    /// 单机模式不再播种登录账号；旧库中的 app_user 表保留不删（模型已不映射）。
    /// </summary>
    public static Task InitializeAsync(AppDbContext db, CancellationToken ct = default)
        => InitializeAsync(db, legacyHoles: null, ct);

    /// <summary>
    /// 初始化数据库；可传入旧程序 <c>holes.cfg</c> 解析结果，用于首次建立 BoxA/BoxB 标定档时
    /// 沿用现场自定义的孔径真空度系数（未提供时使用代码内置的旧程序默认表）。
    /// </summary>
    public static async Task InitializeAsync(
        AppDbContext db, LegacyHolesConfig? legacyHoles, CancellationToken ct = default)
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

        // SQLite 运行参数：WAL 持久化；synchronous 保持 FULL（不降低断电持久化保证）；
        // 连接级参数由 SqlitePragmaConnectionInterceptor 在每个连接上统一应用，这里同时设置初始化连接。
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await db.Database.ExecuteSqlRawAsync(
            OnlineTestSystem.Data.Db.SqliteRuntimeConfiguration.ConnectionPragmas, ct);

        // 老库补充历史分页统计覆盖索引（EnsureCreated 新库由模型直接创建；幂等）。
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_testrecord_AddTime_TestValue\" ON \"testrecord\" (\"AddTime\", \"TestValue\");", ct);

        // 老库补齐/替换查询复合索引：按实际 EXPLAIN QUERY PLAN 验证命中的索引集合。
        await EnsureQueryIndexesAsync(db, ct);

        // 业务版本号与触发器：测试主记录新增/更新/删除/补存后自动递增，供质量统计缓存即时失效。
        await EnsureBusinessVersionSchemaAsync(db, ct);

        // 历史索引回填的状态表与部分索引（只建结构，不扫全表；回填由后台服务按批处理）。
        await EnsureBackfillSchemaAsync(db, ct);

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
                    CurrentLimitA = SupplyTypeRules.AcCurrentLimitA,
                    OpenHosize = 50,
                    FlowUnit = FlowUnit.LiterPerSecond,
                    NgTime = 2,
                    EnableOpenTest = true,
                    EnableVacTest = true,
                    LegacyDivideMaxHBy3 = true,
                    LabelWidthMm = 60,
                    LabelHeightMm = 40,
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
                    CurrentLimitA = SupplyTypeRules.AcCurrentLimitA,
                    OpenHosize = 50,
                    FlowUnit = FlowUnit.CubicMeterPerMinute,
                    NgTime = 2,
                    EnableOpenTest = true,
                    EnableVacTest = true,
                    LegacyDivideMaxHBy3 = true,
                    LabelWidthMm = 60,
                    LabelHeightMm = 40,
                    AddTime = DateTime.Now
                });
        }

        // 按箱型的标定系数（旧程序口径）：BoxB = IEC62885-2（B 箱），BoxA = ASTM F558（A 箱）。
        // 新库两套都播种：标量系数全部为 1（旧程序 oldsrc 没有这些系数），孔径表沿用旧程序
        // holes.cfg 的 HKB/HKA（A 箱孔英寸值转 mm）；旧库若缺某一箱行从 Default 档补齐。
        var existingProfiles = await db.CalibrationProfiles.ToListAsync(ct);
        var template = existingProfiles.FirstOrDefault(x =>
            string.Equals(x.ProfileKey, CalibrationProfile.DefaultProfileKey, StringComparison.OrdinalIgnoreCase));
        var boxB = existingProfiles.FirstOrDefault(x =>
            string.Equals(x.ProfileKey, CalibrationProfile.BoxBProfileKey, StringComparison.OrdinalIgnoreCase));
        var boxA = existingProfiles.FirstOrDefault(x =>
            string.Equals(x.ProfileKey, CalibrationProfile.BoxAProfileKey, StringComparison.OrdinalIgnoreCase));
        if (boxB == null)
        {
            boxB = CloneCalibrationProfile(CalibrationProfile.BoxBProfileKey, template, legacyHoles);
            db.CalibrationProfiles.Add(boxB);
        }
        if (boxA == null)
        {
            boxA = CloneCalibrationProfile(CalibrationProfile.BoxAProfileKey, template, legacyHoles);
            db.CalibrationProfiles.Add(boxA);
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
                Com4I4D = "COM1",
                ComZWD415 = "COM2",
                Com218A = "COM3",
                ComDwsp = "COM4",
                ComPowerSupply = "COM5",
                ComAcPowerSource = "COM6",
                UseMockHardware = false,
                Language = "zh-CN"
            });
        }

        // v3：新建机型补齐分步限值。老库升级由迁移 SQL 回填，这里只处理本次会话新建的实体，
        // 幂等：已有步骤限值的机型不会被改写。
        foreach (var model in db.VacuumSettings.Local)
        {
            model.EnsureStepLimits();
        }

        // 历史派生列回填不在启动路径同步执行：由 TestRecordIndexBackfillService 后台分批处理，
        // 避免百万级历史数据把启动时间拉长到数分钟。
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// 历史查询复合索引（幂等）：
    /// · 新增按机型、NG、机型+NG、规格版本的 (AddTime, RecId) 复合索引；
    /// · 新索引前缀可覆盖原单列 ModelName / TestValue，删除单列索引以减少每台产品写入成本；
    /// · 原始采样表用 (RunRecId, ElapsedMs, Sequence) 取代旧的 Step/Sequence 与单列索引。
    /// 新库由 EnsureCreated 从 EF 模型直接创建；这里负责老库升级。
    /// </summary>
    public static async Task EnsureQueryIndexesAsync(AppDbContext db, CancellationToken ct = default)
    {
        string[] statements =
        {
            "CREATE INDEX IF NOT EXISTS \"IX_testrecord_ModelName_AddTime_RecId\" ON \"testrecord\" (\"ModelName\", \"AddTime\", \"RecId\");",
            "CREATE INDEX IF NOT EXISTS \"IX_testrecord_TestValue_AddTime_RecId\" ON \"testrecord\" (\"TestValue\", \"AddTime\", \"RecId\");",
            "CREATE INDEX IF NOT EXISTS \"IX_testrecord_ModelName_TestValue_AddTime_RecId\" ON \"testrecord\" (\"ModelName\", \"TestValue\", \"AddTime\", \"RecId\");",
            "CREATE INDEX IF NOT EXISTS \"IX_testrecord_SpecVersionKey_AddTime_RecId\" ON \"testrecord\" (\"SpecVersionKey\", \"AddTime\", \"RecId\");",
            "CREATE INDEX IF NOT EXISTS \"IX_test_sample_RunRecId_ElapsedMs_Sequence\" ON \"test_sample\" (\"RunRecId\", \"ElapsedMs\", \"Sequence\");",
            "DROP INDEX IF EXISTS \"IX_testrecord_ModelName\";",
            "DROP INDEX IF EXISTS \"IX_testrecord_TestValue\";",
            "DROP INDEX IF EXISTS \"IX_test_sample_RunRecId_Step_Sequence\";",
            "DROP INDEX IF EXISTS \"IX_test_sample_RunRecId\";"
        };
        foreach (string sql in statements)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
    }

    /// <summary>回填状态表的任务键。</summary>
    public const string BackfillTaskKey = "testrecord-index";

    /// <summary>
    /// 创建历史索引回填所需的状态表与部分索引（幂等）。
    /// <para>
    /// 部分索引只包含 MeasuredItemMask 仍为 NULL 的行：已迁移的库索引为空，
    /// 回填分页查询与启动 EXISTS 探测都能命中该索引，不再全表扫描。
    /// </para>
    /// </summary>
    public static async Task EnsureBackfillSchemaAsync(AppDbContext db, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS \"backfill_state\" (" +
            "\"TaskKey\" TEXT NOT NULL CONSTRAINT \"PK_backfill_state\" PRIMARY KEY," +
            "\"Processed\" INTEGER NOT NULL," +
            "\"Total\" INTEGER NOT NULL," +
            "\"LastRecId\" TEXT NULL," +
            "\"IsCompleted\" INTEGER NOT NULL," +
            "\"UpdatedAt\" TEXT NOT NULL);",
            ct);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS \"IX_testrecord_backfill_pending\" " +
            "ON \"testrecord\" (\"AddTime\", \"RecId\") WHERE \"MeasuredItemMask\" IS NULL;",
            ct);
    }

    /// <summary>
    /// 创建业务版本表与 testrecord 增删改触发器（幂等）。
    /// 触发器在任何写入路径（主记录、补存、归档删除、恢复、演示数据、直接 SQL）后递增版本号，
    /// 解决「补存旧记录/删除/修改时最大 AddTime 不变导致缓存不失效」的问题。
    /// </summary>
    public static async Task EnsureBusinessVersionSchemaAsync(AppDbContext db, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS \"data_version\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_data_version\" PRIMARY KEY, \"Version\" INTEGER NOT NULL);",
            ct);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT OR IGNORE INTO \"data_version\" (\"Id\", \"Version\") VALUES (1, 0);", ct);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER IF NOT EXISTS \"trg_testrecord_insert_bump_version\" AFTER INSERT ON \"testrecord\" " +
            "BEGIN UPDATE \"data_version\" SET \"Version\" = \"Version\" + 1 WHERE \"Id\" = 1; END;", ct);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER IF NOT EXISTS \"trg_testrecord_update_bump_version\" AFTER UPDATE ON \"testrecord\" " +
            "BEGIN UPDATE \"data_version\" SET \"Version\" = \"Version\" + 1 WHERE \"Id\" = 1; END;", ct);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER IF NOT EXISTS \"trg_testrecord_delete_bump_version\" AFTER DELETE ON \"testrecord\" " +
            "BEGIN UPDATE \"data_version\" SET \"Version\" = \"Version\" + 1 WHERE \"Id\" = 1; END;", ct);
    }

    /// <summary>读取业务版本号；未初始化触发器的基础设施（如测试只 EnsureCreated）时按需补建。</summary>
    public static async Task<long> GetBusinessVersionAsync(AppDbContext db, CancellationToken ct = default)
    {
        try
        {
            long version = await db.Database
                .SqlQueryRaw<long>("SELECT COALESCE((SELECT \"Version\" FROM \"data_version\" WHERE \"Id\" = 1), -1) AS \"Value\"")
                .SingleAsync(ct);
            if (version >= 0) return version;
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
        }
        return await CreateAndReadVersionAsync(db, ct);
    }

    private static async Task<long> CreateAndReadVersionAsync(AppDbContext db, CancellationToken ct)
    {
        await EnsureBusinessVersionSchemaAsync(db, ct);
        return await db.Database
            .SqlQueryRaw<long>("SELECT \"Version\" AS \"Value\" FROM \"data_version\" WHERE \"Id\" = 1")
            .SingleAsync(ct);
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

            // EnsureCreated 建出的库没有迁移历史，需要补基线。
            // 不能简单地「补 InitialCreate」或「补全部」：
            //   · 只补 InitialCreate：若建库时已用新模型，下一条迁移会重复 ADD COLUMN 崩库；
            //   · 补全部：若建库时是旧模型，新表/新列永远不会被创建。
            // 因此按迁移顺序逐条探测该迁移的「指纹」（表/列是否存在），
            // 命中多少条就补多少条，剩余的交由 MigrateAsync 正常执行。
            // ⚠️ 每次新增迁移，必须在上面的 MigrationProbes 里补一条指纹。
            int appliedCount = 0;
            foreach (var migration in db.Database.GetMigrations())
            {
                var probe = MigrationProbes.FirstOrDefault(p => migration.Contains(p.Suffix, StringComparison.Ordinal)).Probe;
                if (probe == null) break;
                if (!await probe(conn, ct)) break;
                appliedCount++;
            }

            var applied = db.Database.GetMigrations().Take(appliedCount).ToList();
            foreach (var migration in applied)
            {
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({0}, {1});",
                    new object[] { migration, EfProductVersion },
                    ct);
            }
        }
    }

    /// <summary>
    /// 写进 __EFMigrationsHistory 的 EF Core 版本号。
    ///
    /// 以前硬编码 "8.0.11"：升级 EF Core 之后新库记录的还是旧版本，
    /// 而 EF 自己迁移时是按这个值判断「库是哪个版本建的」。现在从运行时程序集读，
    /// 版本跟着依赖走，不会出现「代码 9.x、库记录 8.0.11」的错配。
    /// </summary>
    private static readonly string EfProductVersion = ResolveEfProductVersion();

    private static string ResolveEfProductVersion()
    {
        var assembly = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;

        // InformationalVersion 形如 "8.0.11+9b0c1f2a..."，去掉源码版本后缀
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0];

        return assembly.GetName().Version?.ToString(3) ?? "8.0.0";
    }

    /// <summary>
    /// 已登记的迁移指纹后缀。顺序必须与迁移顺序一致，看到第一个缺探针的迁移就停。
    /// 公开出来是为了让测试核对「每个迁移都有对应探针」——漏补探针会让旧库升级时静默中断。
    /// </summary>
    public static IEnumerable<string> ProbeSuffixes => MigrationProbes.Select(p => p.Suffix);

    /// <summary>
    /// 迁移指纹：判断「这个迁移引入的表/列」在库里是否已经存在。
    /// 顺序必须与迁移顺序一致，遇到第一个缺失即停止。
    /// </summary>
    private static readonly (string Suffix, Func<System.Data.Common.DbConnection, CancellationToken, Task<bool>> Probe)[] MigrationProbes =
    {
        ("InitialCreate", async (conn, ct) => await TableExistsAsync(conn, "password", ct)),
        ("AddReportAndLabelFields", async (conn, ct) =>
            await ColumnExistsAsync(conn, "testrecord", "SpecSnapshotJson", ct)
            && await ColumnExistsAsync(conn, "runtime_settings", "LabelPrinterName", ct)),
        ("AddDeviceOps", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "AutoReconnect", ct)
            && await TableExistsAsync(conn, "device_event", ct)),
        // 单机模式模型已不映射 app_user（旧库表保留不删），EnsureCreated 建出的新库没有该表；
        // 这两张表由同一条迁移一起创建，用 audit_entry 作为指纹即可避免重复执行迁移。
        ("AddUsersRolesAndAudit", async (conn, ct) =>
            await TableExistsAsync(conn, "audit_entry", ct)),
        ("AddAuditIntegrity", async (conn, ct) =>
            await ColumnExistsAsync(conn, "audit_entry", "Hash", ct)
            && await ColumnExistsAsync(conn, "audit_entry", "PrevHash", ct)
            && await ColumnExistsAsync(conn, "runtime_settings", "AuditRetentionDays", ct)),
        ("AddQualityAlerts", async (conn, ct) => await TableExistsAsync(conn, "quality_alert", ct)),
        ("AddBackupDirectory", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "BackupDirectory", ct)),
        ("AddBackupIntervalHours", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "BackupIntervalHours", ct)),
        ("AddModelTestSettings", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "UseBarcode", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "CalibrationProfileKey", ct)),
        ("EnsureUniqueQualityAlertKey", async (conn, ct) =>
            await IndexIsUniqueAsync(conn, "quality_alert", "IX_quality_alert_AlertKey", ct)
            && !await ColumnExistsAsync(conn, "runtime_settings", "EnableOpenTest", ct)),
        // v3：分步限值表。EnsureCreated 建库时若已含新模型，这条指纹命中，
        // 迁移不会重复 CREATE TABLE。
        ("AddModelStepLimits", async (conn, ct) => await TableExistsAsync(conn, "model_step_limits", ct)),
        // 空迁移（SQLite 的 TEXT 无长度约束），永远视为已应用
        ("WidenSpecSnapshotJson", (conn, ct) => Task.FromResult(true)),
        // 判定项开关列：空串表示按步骤默认，因此只要列在就算已应用
        ("AddStepJudgedItems", async (conn, ct) =>
            await ColumnExistsAsync(conn, "model_step_limits", "JudgedItems", ct)),
        // 全开/全闭派生量：8 列一起加，探测第一列即可
        ("AddOpenVacDerivedFields", async (conn, ct) =>
            await ColumnExistsAsync(conn, "testrecord", "TestOpenVac", ct)),
        // 步骤执行顺序：空串 = 默认顺序，因此只要列在就算已应用
        ("AddModelStepOrder", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "StepOrder", ct)),
        // 直流电源设置：端口/启用开关/协议类型三列一起加，探测端口列即可
        ("AddPowerSupplySettings", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "ComPowerSupply", ct)),
        // 变频电源设置：端口/启用开关两列一起加，探测端口列即可
        ("AddAcPowerSourceSettings", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "ComAcPowerSource", ct)),
        // IO 通道映射 JSON 列：空串 = 默认映射
        ("AddIoChannelMap", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "IoChannelMapJson", ct)),
        // 配方供电类型（交流/直流）：INTEGER 列，默认 0 = 交流
        ("AddModelPowerSupplyType", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "PowerSupplyType", ct)),
        // 欧标/国标/美标支持：标准/供电参数 + 记录标准/空气瓦特列
        // （申报值相关列已在 RemoveDeclaredValues 中移除，不再作为指纹条件）
        ("AddStandardsSupport", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "Standard", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "RatedFrequencyHz", ct)
            && await ColumnExistsAsync(conn, "testrecord", "Standard", ct)
            && await ColumnExistsAsync(conn, "testrecord", "ExportAirWatts", ct)),
        // 电池产品 / 额定电压范围：探测电池标记与范围下限即可
        ("AddBatteryAndVoltageRangeSupport", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "IsBatteryProduct", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "RatedVoltageMin", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "RatedVoltageMax", ct)),
        // 清理旧兼容字段：FlowUnit 新列存在且旧风量单位列已移除
        ("RemoveLegacyCompat", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "FlowUnit", ct)
            && !await ColumnExistsAsync(conn, "vacuumset", "UnitIsLiterPerSec", ct)),
        // 专业报告支持：新表 + 记录报告字段 + 标定证书列
        ("AddProfessionalReportSupport", async (conn, ct) =>
            await TableExistsAsync(conn, "report_station_profile", ct)
            && await TableExistsAsync(conn, "report_issuance", ct)
            && await ColumnExistsAsync(conn, "testrecord", "ReportNo", ct)
            && await ColumnExistsAsync(conn, "calibration_profiles", "CertificateNo", ct)),
        // 启动/复位判据：复位电流阈值、连续有效时间、条码正则
        ("AddStartGuardParameters", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "PowerOffResetCurrentA", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "StartCurrentHoldMs", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "BarcodePattern", ct)),
        // 环境策略与配方环境范围：运行策略列 + 配方环境上下限列
        ("AddEnvironmentPolicyAndRanges", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "EnvironmentProcessingPolicy", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "EnvironmentRequirementMode", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "EnvTempMinC", ct)),
        // 效率数值列：老字符串数据在迁移后由 EfficiencyMigrationAuditor 审计回填
        ("AddExportEfficiencyPct", async (conn, ct) =>
            await ColumnExistsAsync(conn, "testrecord", "ExportEfficiencyPct", ct)),
        // 自适应稳定判断参数：九列一起加，探测开关与关键等待/窗口列
        ("AddAdaptiveStability", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "AdaptiveStabilityEnabled", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveMinWaitMs", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveMaxWaitMs", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveWindowSize", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveStableWindows", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptivePowerFluctuationPct", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveVacuumFluctuationPct", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveSamplingIntervalMs", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "AdaptiveStabilitySteps", ct)),
        // 原始测试数据：运行索引/步骤/采样/事件/计算与设备快照六张表
        ("AddTestRunRawData", async (conn, ct) =>
            await TableExistsAsync(conn, "test_run", ct)
            && await TableExistsAsync(conn, "test_step_record", ct)
            && await TableExistsAsync(conn, "test_sample", ct)
            && await TableExistsAsync(conn, "test_event", ct)
            && await TableExistsAsync(conn, "test_calculation_snapshot", ct)
            && await TableExistsAsync(conn, "test_device_snapshot", ct)),
        // 测试终态与仅测量模式：配方标记 + 记录终态/原因码三列
        ("AddTestVerdictFields", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "MeasurementOnlyMode", ct)
            && await ColumnExistsAsync(conn, "testrecord", "TestVerdict", ct)
            && await ColumnExistsAsync(conn, "testrecord", "VerdictReasonCode", ct)),
        // 数据质量处理层：采样点处理后值与质量标志 + 计算快照中的数据质量报告
        ("AddDataQualitySampling", async (conn, ct) =>
            await ColumnExistsAsync(conn, "test_sample", "ProcessedVoltageV", ct)
            && await ColumnExistsAsync(conn, "test_sample", "DataQualityFlags", ct)
            && await ColumnExistsAsync(conn, "test_calculation_snapshot", "DataQualityJson", ct)),
        // 历史查询索引：测量项掩码/规格版本键派生列 + (AddTime, RecId) 复合索引
        ("AddTestRecordQueryIndexes", async (conn, ct) =>
            await ColumnExistsAsync(conn, "testrecord", "SpecVersionKey", ct)
            && await ColumnExistsAsync(conn, "testrecord", "MeasuredItemMask", ct)
            && await ColumnExistsAsync(conn, "testrecord", "NgItemMask", ct)
            && await IndexExistsAsync(conn, "testrecord", "IX_testrecord_AddTime_RecId", ct)),
        // 电参数仪端口列改名：新列存在且旧列已移除
        ("RenamePowerMeterPortColumn", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "ComZWD415", ct)
            && !await ColumnExistsAsync(conn, "runtime_settings", "Com871XC", ct)),
        // 移除配方频率容差与限流（CurrentLimitA 已由后续 AddRecipeCurrentLimit 恢复，指纹只看频率容差列已删）
        ("RemoveRecipeFrequencyToleranceAndCurrentLimit", async (conn, ct) =>
            !await ColumnExistsAsync(conn, "vacuumset", "FrequencyTolerancePct", ct)),
        // SN 子串比对：开关与判定字符串两列一起加，探测开关列即可
        ("AddBarcodeMatchRule", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "BarcodeMatchEnabled", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "BarcodeMatchText", ct)),
        // 按孔径的真空度系数表：标定档 JSON 列
        ("AddCalibrationHoleFactors", async (conn, ct) =>
            await ColumnExistsAsync(conn, "calibration_profiles", "HoleFactorsJson", ct)),
        // 旧版全局电压设置：试验电压 / 电压差阈值 / 直流补偿 / 直流小数位
        ("AddLegacyVoltageSettings", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "TestVoltage", ct)
            && await ColumnExistsAsync(conn, "runtime_settings", "VoltageDifferenceLimitV", ct)
            && await ColumnExistsAsync(conn, "runtime_settings", "DcVoltageCompensation", ct)
            && await ColumnExistsAsync(conn, "runtime_settings", "DcVoltageDecimalPlaces", ct)),
        // 统一标定系数（移除 Amend3a/Amend3b 两档）：新库尚无标定行视为已满足；
        // 旧库有 Amend3a/Amend3b 但还没有 Default 行时必须真正执行数据迁移。
        ("UnifyCalibrationProfile", async (conn, ct) =>
            await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "Default", ct)
            || !await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "Amend3a", ct)
               && !await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "Amend3b", ct)),
        // 配方程控电源限流：默认按生效供电类型取设备最大电流（交流 30 A / 直流 20 A）
        ("AddRecipeCurrentLimit", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "CurrentLimitA", ct)),
        // 按箱型拆分标定档（BoxB/BoxA）：新库无旧标定行时视为已满足，旧库有 Default/Amend 行时必须真正执行数据迁移
        ("SplitCalibrationByBox", async (conn, ct) =>
            await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "BoxB", ct)
            && await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "BoxA", ct)
            || !await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "Default", ct)
               && !await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "Amend3a", ct)
               && !await RowExistsAsync(conn, "calibration_profiles", "ProfileKey", "Amend3b", ct)),
        // 旧库升级后 BoxA/BoxB 的孔径系数表还是空串时，由迁移回填旧 holes.cfg 默认表；
        // 新库 EnsureCreated 由播种逻辑直接写入，不依赖本迁移。
        ("SeedLegacyHoleFactors", (conn, ct) => NoEmptyBoxHoleFactorsAsync(conn, ct)),
        // 多孔全曲线最大值字段与老程序 UseMaxRecord 开关
        ("AddLegacyCurveFields", async (conn, ct) =>
            await ColumnExistsAsync(conn, "testrecord", "MaxP2Cal", ct)
            && await ColumnExistsAsync(conn, "testrecord", "MaxFlowCal", ct)
            && await ColumnExistsAsync(conn, "testrecord", "CurvePointsJson", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "UseMaxRecord", ct)),
        // 转速采集设置（老程序 [RPM] 开关 / SDD4040 串口）
        ("AddRpmSettings", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "EnableRpmSensor", ct)
            && await ColumnExistsAsync(conn, "runtime_settings", "ComRpm", ct)),
        // 待机产品接入检测自动开测全局开关：默认关闭
        ("AddStandbyProductDetection", async (conn, ct) =>
            await ColumnExistsAsync(conn, "runtime_settings", "EnableStandbyProductDetection", ct)),
        // 完整移除申报值核查：vacuumset 的 5 列已删除
        ("RemoveDeclaredValues", async (conn, ct) =>
            !await ColumnExistsAsync(conn, "vacuumset", "DeclaredInputPowerW", ct)
            && !await ColumnExistsAsync(conn, "vacuumset", "DeclaredValuesParticipateInJudgement", ct)),
        // 报表参数（机型级）：配方与测试记录各加电机型号 / 产品名称 / 产品型号三列
        ("AddReportParameters", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "MotorModel", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "ProductName", ct)
            && await ColumnExistsAsync(conn, "vacuumset", "ProductModel", ct)
            && await ColumnExistsAsync(conn, "testrecord", "MotorModel", ct)
            && await ColumnExistsAsync(conn, "testrecord", "ProductName", ct)
            && await ColumnExistsAsync(conn, "testrecord", "ProductModel", ct)),
        // 移除系统设置页的电源启用开关：runtime_settings 的 EnablePowerSupply / EnableAcPowerSource 两列已删除
        ("RemoveSupplyEnableSwitches", async (conn, ct) =>
            !await ColumnExistsAsync(conn, "runtime_settings", "EnablePowerSupply", ct)
            && !await ColumnExistsAsync(conn, "runtime_settings", "EnableAcPowerSource", ct)),
        // 移除环境仪表启用开关：runtime_settings 的 EnableTempHumiSensor 列已删除
        ("RemoveTempHumiEnableSwitch", async (conn, ct) =>
            !await ColumnExistsAsync(conn, "runtime_settings", "EnableTempHumiSensor", ct)),
        // 孔板厚度：配方表新增 OrificePlateThicknessMm 列（默认 2.0 mm）
        ("AddRecipeOrificePlateThickness", async (conn, ct) =>
            await ColumnExistsAsync(conn, "vacuumset", "OrificePlateThicknessMm", ct)),
        // 规格版本键口径升级：旧派生列（非 v2: 前缀）视为尚未升级，迁移会清空并交给后台回填
        ("RecomputeSpecVersionKeys", (conn, ct) => NoLegacySpecVersionKeysAsync(conn, ct))
    };

    private static async Task<bool> NoLegacySpecVersionKeysAsync(
        System.Data.Common.DbConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM \"testrecord\" " +
            "WHERE \"SpecVersionKey\" IS NOT NULL AND \"SpecVersionKey\" NOT LIKE 'v2:%';";
        try
        {
            return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 0;
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return true;
        }
    }

    private static async Task<bool> NoEmptyBoxHoleFactorsAsync(
        System.Data.Common.DbConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM \"calibration_profiles\" WHERE \"ProfileKey\" IN ('BoxA','BoxB') " +
            "AND (\"HoleFactorsJson\" IS NULL OR \"HoleFactorsJson\" = '');";
        try
        {
            return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 0;
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // 表尚未建立（更早的迁移尚未执行）：按已满足处理，后续迁移会继续执行并建表。
            return true;
        }
    }

    private static async Task<bool> IndexExistsAsync(
        System.Data.Common.DbConnection connection,
        string table,
        string indexName,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA index_list(\"{table}\");";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (string.Equals(reader.GetString(1), indexName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task<bool> IndexIsUniqueAsync(
        System.Data.Common.DbConnection connection,
        string table,
        string indexName,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA index_list(\"{table}\");";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (string.Equals(reader.GetString(1), indexName, StringComparison.OrdinalIgnoreCase))
                return reader.GetInt64(2) == 1;
        }
        return false;
    }

    private static async Task<bool> TableExistsAsync(
        System.Data.Common.DbConnection connection,
        string table,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = table;
        command.Parameters.Add(parameter);
        object? result = await command.ExecuteScalarAsync(ct);
        return Convert.ToInt64(result) > 0;
    }

    private static async Task<bool> RowExistsAsync(
        System.Data.Common.DbConnection connection,
        string table,
        string column,
        string value,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\" WHERE \"{column}\" = $value;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$value";
        parameter.Value = value;
        command.Parameters.Add(parameter);
        object? result = await command.ExecuteScalarAsync(ct);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static async Task<bool> ColumnExistsAsync(
        System.Data.Common.DbConnection connection,
        string table,
        string column,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>按目标箱型键复制标定系数；source 为空时使用旧程序口径默认值（标量系数全 1 + 旧孔径表）。</summary>
    private static CalibrationProfile CloneCalibrationProfile(
        string profileKey, CalibrationProfile? source, LegacyHolesConfig? legacyHoles = null)
    {
        if (source == null)
        {
            TestBox box = TestBoxes.FromProfileKey(profileKey) ?? TestBox.B;
            CalibrationProfile created = LegacyCalibrationDefaults.CreateProfile(box, legacyHoles);
            created.ProfileKey = profileKey;
            return created;
        }

        return new CalibrationProfile
        {
            ProfileKey = profileKey,
            KP2 = source.KP2,
            KEta = source.KEta,
            KOpenQ = source.KOpenQ,
            KOpenCur = source.KOpenCur,
            KOpenPow = source.KOpenPow,
            KShutH = source.KShutH,
            KRpm = source.KRpm,
            StandardVoltage = source.StandardVoltage,
            HoleFactorsJson = string.IsNullOrWhiteSpace(source.HoleFactorsJson)
                ? LegacyCalibrationDefaults.HoleFactorsJsonFor(profileKey, legacyHoles)
                : source.HoleFactorsJson,
            CertificateNo = source.CertificateNo,
            CalibratedAt = source.CalibratedAt,
            ValidUntil = source.ValidUntil,
            Laboratory = source.Laboratory,
            StandardDeviceModel = source.StandardDeviceModel,
            StandardDeviceSerialNumber = source.StandardDeviceSerialNumber,
            UncertaintyPct = source.UncertaintyPct
        };
    }
}
