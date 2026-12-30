using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProfessionalReportSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.AddColumn<string>(
                name: "OperatorDisplayName",
                table: "testrecord",
                type: "TEXT",
                maxLength: 60,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OperatorUserName",
                table: "testrecord",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ReasonCode",
                table: "testrecord",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ReportNo",
                table: "testrecord",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "ReportTemplateKind",
                table: "testrecord",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ReportTemplateVersion",
                table: "testrecord",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SamplePointsJson",
                table: "testrecord",
                type: "TEXT",
                maxLength: 8000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "TestEndedAt",
                table: "testrecord",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TestStartedAt",
                table: "testrecord",
                type: "TEXT",
                nullable: true);


            migrationBuilder.AddColumn<DateTime>(
                name: "CalibratedAt",
                table: "calibration_profiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CertificateNo",
                table: "calibration_profiles",
                type: "TEXT",
                maxLength: 80,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Laboratory",
                table: "calibration_profiles",
                type: "TEXT",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "StandardDeviceModel",
                table: "calibration_profiles",
                type: "TEXT",
                maxLength: 80,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "StandardDeviceSerialNumber",
                table: "calibration_profiles",
                type: "TEXT",
                maxLength: 80,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "UncertaintyPct",
                table: "calibration_profiles",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidUntil",
                table: "calibration_profiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "report_issuance",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReportNo = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    TemplateKind = table.Column<int>(type: "INTEGER", nullable: false),
                    TemplateVersion = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    RecordId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    BatchKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    GeneratedBy = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ReviewedBy = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    FilePath = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_report_issuance", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "report_station_profile",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    CompanyAddress = table.Column<string>(type: "TEXT", maxLength: 240, nullable: false),
                    CompanyContact = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    LogoPath = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    DeviceCode = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    StationCode = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    LineCode = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    IoModel = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    IoSerialNumber = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    PowerMeterModel = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    PowerMeterSerialNumber = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    PressureMeterModel = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    PressureMeterSerialNumber = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    TempHumiModel = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    TempHumiSerialNumber = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    StandardVersion = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    MethodNumber = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    ReportNoPrefix = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    TemplateVersion = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_report_station_profile", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_ReportNo",
                table: "testrecord",
                column: "ReportNo");

            migrationBuilder.CreateIndex(
                name: "IX_report_issuance_GeneratedAt",
                table: "report_issuance",
                column: "GeneratedAt");

            migrationBuilder.CreateIndex(
                name: "IX_report_issuance_RecordId",
                table: "report_issuance",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_report_issuance_ReportNo",
                table: "report_issuance",
                column: "ReportNo",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "report_issuance");

            migrationBuilder.DropTable(
                name: "report_station_profile");

            migrationBuilder.DropIndex(
                name: "IX_testrecord_ReportNo",
                table: "testrecord");

            migrationBuilder.DropColumn(

                name: "OperatorDisplayName",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "OperatorUserName",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "ReasonCode",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "ReportNo",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "ReportTemplateKind",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "ReportTemplateVersion",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "SamplePointsJson",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestEndedAt",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestStartedAt",
                table: "testrecord");

            migrationBuilder.DropColumn(

                name: "CalibratedAt",
                table: "calibration_profiles");

            migrationBuilder.DropColumn(
                name: "CertificateNo",
                table: "calibration_profiles");

            migrationBuilder.DropColumn(
                name: "Laboratory",
                table: "calibration_profiles");

            migrationBuilder.DropColumn(
                name: "StandardDeviceModel",
                table: "calibration_profiles");

            migrationBuilder.DropColumn(
                name: "StandardDeviceSerialNumber",
                table: "calibration_profiles");

            migrationBuilder.DropColumn(
                name: "UncertaintyPct",
                table: "calibration_profiles");

            migrationBuilder.DropColumn(
                name: "ValidUntil",
                table: "calibration_profiles");
        }
    }
}
