using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261207140000_EnsureUniqueQualityAlertKey")]
public sealed class EnsureUniqueQualityAlertKey : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE "runtime_settings_new" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_runtime_settings" PRIMARY KEY AUTOINCREMENT,
                "ActiveModelName" TEXT NOT NULL,
                "AuditRetentionDays" INTEGER NOT NULL,
                "AutoBackup" INTEGER NOT NULL,
                "AutoReconnect" INTEGER NOT NULL,
                "BackupDirectory" TEXT NOT NULL,
                "BackupIntervalHours" INTEGER NOT NULL,
                "BackupRetention" INTEGER NOT NULL,
                "Com218A" TEXT NOT NULL,
                "Com4I4D" TEXT NOT NULL,
                "Com871XC" TEXT NOT NULL,
                "ComDwsp" TEXT NOT NULL,
                "DefaultHumidityRh" REAL NOT NULL,
                "DefaultPressureKpa" REAL NOT NULL,
                "DefaultTempC" REAL NOT NULL,
                "EnableTempHumiSensor" INTEGER NOT NULL,
                "LabelPrinterName" TEXT NOT NULL,
                "Language" TEXT NOT NULL,
                "SessionTimeoutMinutes" INTEGER NOT NULL,
                "UseMockHardware" INTEGER NOT NULL
            );
            INSERT INTO "runtime_settings_new" (
                "Id", "ActiveModelName", "AuditRetentionDays", "AutoBackup", "AutoReconnect",
                "BackupDirectory", "BackupIntervalHours", "BackupRetention",
                "Com218A", "Com4I4D", "Com871XC", "ComDwsp",
                "DefaultHumidityRh", "DefaultPressureKpa", "DefaultTempC",
                "EnableTempHumiSensor", "LabelPrinterName", "Language",
                "SessionTimeoutMinutes", "UseMockHardware"
            )
            SELECT
                "Id", "ActiveModelName", "AuditRetentionDays", "AutoBackup", "AutoReconnect",
                "BackupDirectory", "BackupIntervalHours", "BackupRetention",
                "Com218A", "Com4I4D", "Com871XC", "ComDwsp",
                "DefaultHumidityRh", "DefaultPressureKpa", "DefaultTempC",
                "EnableTempHumiSensor", "LabelPrinterName", "Language",
                "SessionTimeoutMinutes", "UseMockHardware"
            FROM "runtime_settings";
            DROP TABLE "runtime_settings";
            ALTER TABLE "runtime_settings_new" RENAME TO "runtime_settings";
            """);

        migrationBuilder.Sql("""
            DELETE FROM "quality_alert"
            WHERE "Id" NOT IN (
                SELECT MAX("Id")
                FROM "quality_alert"
                GROUP BY "AlertKey"
            );
            """);

        migrationBuilder.DropIndex(
            name: "IX_quality_alert_AlertKey",
            table: "quality_alert");

        migrationBuilder.CreateIndex(
            name: "IX_quality_alert_AlertKey",
            table: "quality_alert",
            column: "AlertKey",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_quality_alert_AlertKey",
            table: "quality_alert");

        migrationBuilder.CreateIndex(
            name: "IX_quality_alert_AlertKey",
            table: "quality_alert",
            column: "AlertKey");

        migrationBuilder.Sql("""
            ALTER TABLE "runtime_settings" ADD COLUMN "LegacyDivideMaxHBy3" INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE "runtime_settings" ADD COLUMN "LabelWidthMm" REAL NOT NULL DEFAULT 60.0;
            ALTER TABLE "runtime_settings" ADD COLUMN "LabelHeightMm" REAL NOT NULL DEFAULT 40.0;
            ALTER TABLE "runtime_settings" ADD COLUMN "EnableVacTest" INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE "runtime_settings" ADD COLUMN "EnableOpenTest" INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE "runtime_settings" ADD COLUMN "EnableEta3Test" INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE "runtime_settings" ADD COLUMN "EnableEta2Test" INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE "runtime_settings" ADD COLUMN "EnableEta1Test" INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE "runtime_settings" ADD COLUMN "DcVoltageThreshold" REAL NOT NULL DEFAULT 60.0;
            ALTER TABLE "runtime_settings" ADD COLUMN "DcSeriesMultiplier" REAL NOT NULL DEFAULT 2.0;
            ALTER TABLE "runtime_settings" ADD COLUMN "AutoPrintLabel" INTEGER NOT NULL DEFAULT 0;
            """);
    }
}
