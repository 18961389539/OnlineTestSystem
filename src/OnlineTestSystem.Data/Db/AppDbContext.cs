using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Db;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<AppPassword> Passwords => Set<AppPassword>();
    public DbSet<VacuumModelSetting> VacuumSettings => Set<VacuumModelSetting>();
    public DbSet<TestRecord> TestRecords => Set<TestRecord>();
    public DbSet<CalibrationProfile> CalibrationProfiles => Set<CalibrationProfile>();
    public DbSet<ShiftStatistics> ShiftStatistics => Set<ShiftStatistics>();
    public DbSet<AppRuntimeSettings> RuntimeSettings => Set<AppRuntimeSettings>();
    public DbSet<DeviceEvent> DeviceEvents => Set<DeviceEvent>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<QualityAlert> QualityAlerts => Set<QualityAlert>();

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
            e.Property(x => x.CalibrationProfileKey).HasMaxLength(20);
            e.HasIndex(x => x.ModelName).IsUnique();
        });

        modelBuilder.Entity<TestRecord>(e =>
        {
            e.ToTable("testrecord");
            e.HasKey(x => x.RecId);
            e.Property(x => x.RecId).HasMaxLength(20);
            e.Property(x => x.Sn).HasMaxLength(45);
            e.Property(x => x.ModelName).HasMaxLength(50);
            e.Property(x => x.TestValue).HasMaxLength(10);
            e.Property(x => x.ExportEta).HasMaxLength(45);
            e.Property(x => x.Unit).HasMaxLength(45);
            e.Property(x => x.SpecSnapshotJson).HasMaxLength(512);
            e.HasIndex(x => x.Sn);
            e.HasIndex(x => x.ModelName);
            e.HasIndex(x => x.AddTime);
        });

        modelBuilder.Entity<CalibrationProfile>(e =>
        {
            e.ToTable("calibration_profiles");
            e.HasKey(x => x.Id);
            e.Property(x => x.ProfileKey).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.ProfileKey).IsUnique();
        });

        modelBuilder.Entity<ShiftStatistics>(e =>
        {
            e.ToTable("shift_statistics");
            e.HasKey(x => x.Id);
            e.Property(x => x.SerialNumber).HasMaxLength(45);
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

        modelBuilder.Entity<AppUser>(e =>
        {
            e.ToTable("app_user");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(40).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(60);
            e.Property(x => x.PasswordHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.UserName).IsUnique();
        });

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
}
