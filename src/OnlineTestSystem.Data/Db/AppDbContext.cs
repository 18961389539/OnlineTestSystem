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
    }
}
