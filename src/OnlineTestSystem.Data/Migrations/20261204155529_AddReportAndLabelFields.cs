using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReportAndLabelFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "EnvHumiRh",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvPressureKpa",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvTempC",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "SpecSnapshotJson",
                table: "testrecord",
                type: "TEXT",
                maxLength: 512,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "AutoPrintLabel",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "LabelHeightMm",
                table: "runtime_settings",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "LabelPrinterName",
                table: "runtime_settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "LabelWidthMm",
                table: "runtime_settings",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EnvHumiRh",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "EnvPressureKpa",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "EnvTempC",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "SpecSnapshotJson",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "AutoPrintLabel",
                table: "runtime_settings");

            migrationBuilder.DropColumn(
                name: "LabelHeightMm",
                table: "runtime_settings");

            migrationBuilder.DropColumn(
                name: "LabelPrinterName",
                table: "runtime_settings");

            migrationBuilder.DropColumn(
                name: "LabelWidthMm",
                table: "runtime_settings");
        }
    }
}
