using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Data.Db;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<AppPassword> Passwords => Set<AppPassword>();
    public DbSet<VacuumModelSetting> VacuumSettings => Set<VacuumModelSetting>();
    public DbSet<ModelStepLimit> ModelStepLimits => Set<ModelStepLimit>();
    public DbSet<TestRecord> TestRecords => Set<TestRecord>();
    public DbSet<CalibrationProfile> CalibrationProfiles => Set<CalibrationProfile>();
    public DbSet<ShiftStatistics> ShiftStatistics => Set<ShiftStatistics>();
    public DbSet<AppRuntimeSettings> RuntimeSettings => Set<AppRuntimeSettings>();
    public DbSet<DeviceEvent> DeviceEvents => Set<DeviceEvent>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<QualityAlert> QualityAlerts => Set<QualityAlert>();
    public DbSet<ReportStationProfile> ReportStationProfiles => Set<ReportStationProfile>();
    public DbSet<ReportIssuance> ReportIssuances => Set<ReportIssuance>();
    public DbSet<TestRun> TestRuns => Set<TestRun>();
    public DbSet<TestStepRecord> TestStepRecords => Set<TestStepRecord>();
    public DbSet<TestSample> TestSamples => Set<TestSample>();
    public DbSet<TestEvent> TestEvents => Set<TestEvent>();
    public DbSet<TestCalculationSnapshot> TestCalculationSnapshots => Set<TestCalculationSnapshot>();
    public DbSet<TestDeviceSnapshot> TestDeviceSnapshots => Set<TestDeviceSnapshot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppPassword>(e =>
        {
            e.ToTable("password");
            e.HasKey(x => x.Id);
            e.Property(x => x.PasswordValue).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<VacuumModelSetting>(e =>
        {
            e.ToTable("vacuumset");
            e.HasKey(x => x.Id);
            e.Property(x => x.ModelName).HasMaxLength(50).IsRequired();
            e.Property(x => x.MotorModel).HasMaxLength(100);
            e.Property(x => x.ProductName).HasMaxLength(100);
            e.Property(x => x.ProductModel).HasMaxLength(100);
            e.Property(x => x.CalibrationProfileKey).HasMaxLength(20);
            e.HasIndex(x => x.ModelName).IsUnique();
            // 分步限值随配方级联删除：删机型时残留的孤儿行会被历史报告误读成「有效限值」
            e.HasMany(x => x.StepLimits)
                .WithOne(x => x.Model)
                .HasForeignKey(x => x.ModelId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ModelStepLimit>(e =>
        {
            e.ToTable("model_step_limits");
            e.HasKey(x => x.Id);
            e.Property(x => x.Step).HasMaxLength(10).IsRequired();
            // 逗号分隔的判定项集合；空串 = 用步骤默认能力
            e.Property(x => x.JudgedItems).HasMaxLength(120);
            e.HasIndex(x => new { x.ModelId, x.Step }).IsUnique();
        });

        modelBuilder.Entity<TestRecord>(e =>
        {
            e.ToTable("testrecord");
            e.HasKey(x => x.RecId);
            e.Property(x => x.RecId).HasMaxLength(20);
            // 列级 COLLATE NOCASE：等值与 LIKE 前缀比较默认继承列排序规则，
            // 索引（也按打开列 collation）才能真正被使用；不再在查询里包 EF.Functions.Collate。
            e.Property(x => x.Sn).HasMaxLength(45).UseCollation("NOCASE");
            e.Property(x => x.ModelName).HasMaxLength(50).UseCollation("NOCASE");
            // 报表参数随记录冻结（老程序 APRecHead.MotorModel / ProductName / ProductModel）
            e.Property(x => x.MotorModel).HasMaxLength(100);
            e.Property(x => x.ProductName).HasMaxLength(100);
            e.Property(x => x.ProductModel).HasMaxLength(100);
            e.Property(x => x.TestValue).HasMaxLength(10).UseCollation("NOCASE");
            e.Property(x => x.ExportEta).HasMaxLength(45);
            e.Property(x => x.Unit).HasMaxLength(45);
            e.Property(x => x.Standard).HasMaxLength(10);
            // v3 起快照还要冻结 5 个步骤各 12 项限值，JSON 从约 450 字符涨到 1200+；
            // SQLite 对 TEXT 不强制长度，这里放宽只为让模型描述与实际内容一致。
            e.Property(x => x.SpecSnapshotJson).HasMaxLength(4000);
            e.Property(x => x.OperatorUserName).HasMaxLength(40);
            e.Property(x => x.OperatorDisplayName).HasMaxLength(60);
            e.Property(x => x.ReportNo).HasMaxLength(40);
            e.Property(x => x.ReportTemplateVersion).HasMaxLength(20);
            e.Property(x => x.ReasonCode).HasMaxLength(40);
            // 每步 3 个采样点 × 最多 5 步，单条记录通常 < 4KB；SQLite TEXT 不强制长度。
            e.Property(x => x.SamplePointsJson).HasMaxLength(8000);
            e.Property(x => x.SpecVersionKey).HasMaxLength(1000);
            e.HasIndex(x => x.Sn);
            // 历史页固定 ORDER BY AddTime DESC, RecId DESC + 时间范围过滤，复合索引可同时消掉排序与回表。
            e.HasIndex(x => new { x.AddTime, x.RecId });
            // 分页统计（时间范围内 OK/NG 计数）覆盖索引：避免为了读 TestValue 回表扫描大 JSON 列。
            e.HasIndex(x => new { x.AddTime, x.TestValue });
            e.HasIndex(x => x.ReportNo);
            // 按机型查询历史 / 5 分钟质量统计：机型等值 + (AddTime, RecId) 排序，消除临时 B-tree 与回表。
            // 前缀可覆盖原单列 ModelName 的等值、计数与前缀 LIKE，故不再保留单列索引。
            e.HasIndex(x => new { x.ModelName, x.AddTime, x.RecId });
            // NG 记录筛选 / 汇总计数：TestValue 等值 + (AddTime, RecId) 排序，覆盖列表与统计。
            e.HasIndex(x => new { x.TestValue, x.AddTime, x.RecId });
            // 指定机型的不合格记录：双等值前缀 + 时间/记录号排序，覆盖列表与计数。
            e.HasIndex(x => new { x.ModelName, x.TestValue, x.AddTime, x.RecId });
            // 配方版本追溯：SpecVersionKey 等值 + (AddTime, RecId) 排序，含 RecId 消除同时间戳右侧排序。
            e.HasIndex(x => new { x.SpecVersionKey, x.AddTime, x.RecId });
        });

        modelBuilder.Entity<CalibrationProfile>(e =>
        {
            e.ToTable("calibration_profiles");
            e.HasKey(x => x.Id);
            e.Property(x => x.ProfileKey).HasMaxLength(20).IsRequired();
            e.Property(x => x.CertificateNo).HasMaxLength(80);
            e.Property(x => x.Laboratory).HasMaxLength(120);
            e.Property(x => x.StandardDeviceModel).HasMaxLength(80);
            e.Property(x => x.StandardDeviceSerialNumber).HasMaxLength(80);
            e.Property(x => x.HoleFactorsJson).HasMaxLength(2000);
            e.HasIndex(x => x.ProfileKey).IsUnique();
        });

        modelBuilder.Entity<ReportStationProfile>(e =>
        {
            e.ToTable("report_station_profile");
            e.HasKey(x => x.Id);
            e.Property(x => x.CompanyName).HasMaxLength(120);
            e.Property(x => x.CompanyAddress).HasMaxLength(240);
            e.Property(x => x.CompanyContact).HasMaxLength(120);
            e.Property(x => x.LogoPath).HasMaxLength(260);
            e.Property(x => x.DeviceCode).HasMaxLength(60);
            e.Property(x => x.StationCode).HasMaxLength(60);
            e.Property(x => x.LineCode).HasMaxLength(60);
            e.Property(x => x.IoModel).HasMaxLength(80);
            e.Property(x => x.IoSerialNumber).HasMaxLength(80);
            e.Property(x => x.PowerMeterModel).HasMaxLength(80);
            e.Property(x => x.PowerMeterSerialNumber).HasMaxLength(80);
            e.Property(x => x.PressureMeterModel).HasMaxLength(80);
            e.Property(x => x.PressureMeterSerialNumber).HasMaxLength(80);
            e.Property(x => x.TempHumiModel).HasMaxLength(80);
            e.Property(x => x.TempHumiSerialNumber).HasMaxLength(80);
            e.Property(x => x.StandardVersion).HasMaxLength(80);
            e.Property(x => x.MethodNumber).HasMaxLength(80);
            e.Property(x => x.ReportNoPrefix).HasMaxLength(20);
            e.Property(x => x.TemplateVersion).HasMaxLength(20);
        });

        modelBuilder.Entity<ReportIssuance>(e =>
        {
            e.ToTable("report_issuance");
            e.HasKey(x => x.Id);
            e.Property(x => x.ReportNo).HasMaxLength(40).IsRequired();
            e.Property(x => x.TemplateVersion).HasMaxLength(20);
            e.Property(x => x.RecordId).HasMaxLength(20);
            e.Property(x => x.BatchKey).HasMaxLength(200);
            e.Property(x => x.GeneratedBy).HasMaxLength(40);
            e.Property(x => x.ReviewedBy).HasMaxLength(40);
            e.Property(x => x.Status).HasMaxLength(20);
            e.Property(x => x.FilePath).HasMaxLength(260);
            e.Property(x => x.ContentHash).HasMaxLength(64);
            e.Property(x => x.SnapshotJson).HasMaxLength(16000);
            e.HasIndex(x => x.ReportNo).IsUnique();
            e.HasIndex(x => x.GeneratedAt);
            e.HasIndex(x => x.RecordId);
        });

        modelBuilder.Entity<ShiftStatistics>(e =>
        {
            e.ToTable("shift_statistics");
            e.HasKey(x => x.Id);
            e.Property(x => x.SerialNumber).HasMaxLength(45);
        });

        modelBuilder.Entity<TestRun>(e =>
        {
            e.ToTable("test_run");
            e.HasKey(x => x.RecId);
            e.Property(x => x.RecId).HasMaxLength(20);
            e.Property(x => x.Sn).HasMaxLength(45);
            e.Property(x => x.ModelName).HasMaxLength(50);
            e.Property(x => x.TestValue).HasMaxLength(10);
            e.Property(x => x.Standard).HasMaxLength(10);
            e.Property(x => x.OperatorUserName).HasMaxLength(40);
            e.Property(x => x.ArchivePath).HasMaxLength(260);
            e.Property(x => x.ArchiveSha256).HasMaxLength(64);
            e.Property(x => x.SummaryJson).HasMaxLength(8000);
            e.HasIndex(x => x.Sn);
            e.HasIndex(x => x.ModelName);
            e.HasIndex(x => x.StartedAt);
        });

        modelBuilder.Entity<TestStepRecord>(e =>
        {
            e.ToTable("test_step_record");
            e.HasKey(x => x.Id);
            e.Property(x => x.RunRecId).HasMaxLength(20).IsRequired();
            e.Property(x => x.Step).HasMaxLength(20).IsRequired();
            e.Property(x => x.StabilityMode).HasMaxLength(40);
            e.Property(x => x.SummaryJson).HasMaxLength(4000);
            e.HasIndex(x => new { x.RunRecId, x.Step });
        });

        modelBuilder.Entity<TestSample>(e =>
        {
            e.ToTable("test_sample");
            e.HasKey(x => x.Id);
            e.Property(x => x.RunRecId).HasMaxLength(20).IsRequired();
            e.Property(x => x.Step).HasMaxLength(20);
            e.Property(x => x.Stage).HasMaxLength(20);
            e.Property(x => x.Quality).HasMaxLength(20);
            e.Property(x => x.QualityReason).HasMaxLength(200);
            e.Property(x => x.DiscardReason).HasMaxLength(200);
            e.Property(x => x.DataQualityFlags).HasMaxLength(200);
            // 原始曲线读取固定按 RunRecId 过滤 + (ElapsedMs, Sequence) 排序。
            // 该复合索引取代原 (RunRecId, Step, Sequence) 与单列 RunRecId，减少采样写入索引数量并消除排序临时表。
            e.HasIndex(x => new { x.RunRecId, x.ElapsedMs, x.Sequence });
        });

        modelBuilder.Entity<TestEvent>(e =>
        {
            e.ToTable("test_event");
            e.HasKey(x => x.Id);
            e.Property(x => x.RunRecId).HasMaxLength(20).IsRequired();
            e.Property(x => x.Step).HasMaxLength(20);
            e.Property(x => x.Category).HasMaxLength(30);
            e.Property(x => x.Action).HasMaxLength(80);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasIndex(x => new { x.RunRecId, x.ElapsedMs });
        });

        modelBuilder.Entity<TestCalculationSnapshot>(e =>
        {
            e.ToTable("test_calculation_snapshot");
            e.HasKey(x => x.Id);
            e.Property(x => x.RunRecId).HasMaxLength(20).IsRequired();
            e.Property(x => x.CalibrationProfile).HasMaxLength(20);
            e.Property(x => x.CalibrationVersion).HasMaxLength(40);
            e.Property(x => x.FormulaVersion).HasMaxLength(40);
            e.Property(x => x.EnvironmentJson).HasMaxLength(4000);
            e.Property(x => x.RawSampleJson).HasMaxLength(4000);
            e.Property(x => x.CalibratedResultJson).HasMaxLength(8000);
            e.Property(x => x.DataQualityJson).HasMaxLength(32000);
            e.HasIndex(x => x.RunRecId).IsUnique();
        });

        modelBuilder.Entity<TestDeviceSnapshot>(e =>
        {
            e.ToTable("test_device_snapshot");
            e.HasKey(x => x.Id);
            e.Property(x => x.RunRecId).HasMaxLength(20).IsRequired();
            e.Property(x => x.SupplyMode).HasMaxLength(30);
            e.Property(x => x.SupplyDevice).HasMaxLength(30);
            e.Property(x => x.SerialNumber).HasMaxLength(60);
            e.Property(x => x.CalibrationProfile).HasMaxLength(20);
            e.Property(x => x.IoChannelMapJson).HasMaxLength(1000);
            e.Property(x => x.ExtraJson).HasMaxLength(4000);
            e.HasIndex(x => x.RunRecId).IsUnique();
        });

        modelBuilder.Entity<AppRuntimeSettings>(e =>
        {
            e.ToTable("runtime_settings");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<DeviceEvent>(e =>
        {
            e.ToTable("device_event");
            e.HasKey(x => x.Id);
            e.Property(x => x.Device).HasMaxLength(20).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            e.Property(x => x.Message).HasMaxLength(500);
            e.HasIndex(x => x.Timestamp);
        });

        // 单机模式已移除账号体系：旧库里的 app_user 表保留不删，模型不再映射它。
        // audit_entry 继续作为本机变更记录使用（配方历史从 SaveModel 快照读取）。
        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit_entry");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(40).IsRequired();
            e.Property(x => x.Role).HasMaxLength(20).IsRequired();
            e.Property(x => x.Action).HasMaxLength(40).IsRequired();
            e.Property(x => x.Target).HasMaxLength(200);
            e.Property(x => x.BeforeJson).HasMaxLength(4000);
            e.Property(x => x.AfterJson).HasMaxLength(4000);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.Property(x => x.PrevHash).HasMaxLength(64);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Action);
            e.HasIndex(x => x.UserName);
        });

        modelBuilder.Entity<QualityAlert>(e =>
        {
            e.ToTable("quality_alert");
            e.HasKey(x => x.Id);
            e.Property(x => x.AlertKey).HasMaxLength(120).IsRequired();
            e.Property(x => x.ModelName).HasMaxLength(50).IsRequired();
            e.Property(x => x.ItemKey).HasMaxLength(20);
            e.Property(x => x.Unit).HasMaxLength(20);
            e.Property(x => x.RuleKey).HasMaxLength(30).IsRequired();
            e.Property(x => x.Message).HasMaxLength(500);
            e.Property(x => x.AcknowledgedBy).HasMaxLength(40);
            e.Property(x => x.Disposition).HasMaxLength(500);
            e.Property(x => x.ResolvedBy).HasMaxLength(40);
            e.HasIndex(x => x.AlertKey).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Severity);
            e.HasIndex(x => x.DetectedAt);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        IndexTestRecords();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        IndexTestRecords();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// 保存前刷新 testrecord 的查询派生列（规格版本键、测量项位掩码）。
    /// 放在 DbContext 层而不是某个 Repository 方法里，保证所有写入路径
    /// （测试引擎、演示数据、测试用例直接 Add）都能得到与记录内容一致的索引。
    /// </summary>
    private void IndexTestRecords()
    {
        foreach (var entry in ChangeTracker.Entries<TestRecord>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
                TestRecordItemIndex.ApplyTo(entry.Entity);
        }
    }
}
