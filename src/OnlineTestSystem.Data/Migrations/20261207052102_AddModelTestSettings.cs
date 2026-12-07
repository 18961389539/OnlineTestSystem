using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddModelTestSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutoPrintLabel",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CalibrationProfileKey",
                table: "vacuumset",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "DcSeriesMultiplier",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 2.0);

            migrationBuilder.AddColumn<double>(
                name: "DcVoltageThreshold",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 60.0);

            migrationBuilder.AddColumn<bool>(
                name: "EnableEta1Test",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EnableEta2Test",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EnableEta3Test",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EnableOpenTest",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "EnableVacTest",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<double>(
                name: "LabelHeightMm",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 40.0);

            migrationBuilder.AddColumn<double>(
                name: "LabelWidthMm",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 60.0);

            migrationBuilder.AddColumn<bool>(
                name: "LegacyDivideMaxHBy3",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "UseBarcode",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // ── 数据回填：把原本存放在全局 runtime_settings 的测试口径参数搬到每个配方 ──
            // 老库升级后若只做 ADD COLUMN，所有机型都会拿到默认值，
            // 现场调过的「真空口径 / DC 缩放 / 标签尺寸 / 自动打印」会静默丢失。
            // 因此以全局值为初值批量回填；此后各机型可独立维护。
            // CalibrationProfileKey 留空 = 沿用「按实测电压自动选档」（Amend3a >150V / Amend3b ≤150V），
            // 与升级前行为完全一致。
            migrationBuilder.Sql("""
                UPDATE "vacuumset" SET
                    "EnableOpenTest"      = (SELECT "EnableOpenTest"      FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "EnableEta1Test"      = (SELECT "EnableEta1Test"      FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "EnableEta2Test"      = (SELECT "EnableEta2Test"      FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "EnableEta3Test"      = (SELECT "EnableEta3Test"      FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "EnableVacTest"       = (SELECT "EnableVacTest"       FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "LegacyDivideMaxHBy3" = (SELECT "LegacyDivideMaxHBy3" FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "DcVoltageThreshold"  = (SELECT "DcVoltageThreshold"  FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "DcSeriesMultiplier"  = (SELECT "DcSeriesMultiplier"  FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "LabelWidthMm"        = (SELECT "LabelWidthMm"        FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "LabelHeightMm"       = (SELECT "LabelHeightMm"       FROM "runtime_settings" ORDER BY "Id" LIMIT 1),
                    "AutoPrintLabel"      = (SELECT "AutoPrintLabel"      FROM "runtime_settings" ORDER BY "Id" LIMIT 1)
                WHERE EXISTS (SELECT 1 FROM "runtime_settings");
                """);

            // UseBarcode 的旧值藏在班次统计里（ShiftStatistics.UseSn），同样回填到配方。
            migrationBuilder.Sql("""
                UPDATE "vacuumset"
                SET "UseBarcode" = (SELECT "UseSn" FROM "shift_statistics" ORDER BY "Id" LIMIT 1)
                WHERE EXISTS (SELECT 1 FROM "shift_statistics");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AutoPrintLabel",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "CalibrationProfileKey",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "DcSeriesMultiplier",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "DcVoltageThreshold",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "EnableEta1Test",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "EnableEta2Test",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "EnableEta3Test",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "EnableOpenTest",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "EnableVacTest",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "LabelHeightMm",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "LabelWidthMm",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "LegacyDivideMaxHBy3",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "UseBarcode",
                table: "vacuumset");
        }
    }
}
