using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTestRunRawData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "test_calculation_snapshot",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunRecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CalibrationProfile = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CalibrationVersion = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ReferenceVoltage = table.Column<double>(type: "REAL", nullable: true),
                    MeasuredVoltage = table.Column<double>(type: "REAL", nullable: true),
                    FormulaVersion = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    EnvironmentJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    RawSampleJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    CalibratedResultJson = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_calculation_snapshot", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "test_device_snapshot",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunRecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    SupplyMode = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    SupplyDevice = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    SetVoltage = table.Column<double>(type: "REAL", nullable: false),
                    SetFrequencyHz = table.Column<double>(type: "REAL", nullable: false),
                    MeasuredVoltage = table.Column<double>(type: "REAL", nullable: true),
                    SerialNumber = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    CalibrationProfile = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    IoChannelMapJson = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ExtraJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    CapturedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_device_snapshot", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "test_event",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunRecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Step = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ElapsedMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Success = table.Column<bool>(type: "INTEGER", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_event", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "test_run",
                columns: table => new
                {
                    RecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false),
                    ModelName = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    LineNum = table.Column<int>(type: "INTEGER", nullable: false),
                    TestValue = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Standard = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    OperatorUserName = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    StepCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AbnormalSampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                    StabilityTimedOut = table.Column<bool>(type: "INTEGER", nullable: false),
                    ArchivePath = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    ArchiveSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ArchiveBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_run", x => x.RecId);
                });

            migrationBuilder.CreateTable(
                name: "test_sample",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunRecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Step = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ElapsedMs = table.Column<long>(type: "INTEGER", nullable: false),
                    VoltageV = table.Column<double>(type: "REAL", nullable: true),
                    CurrentA = table.Column<double>(type: "REAL", nullable: true),
                    PowerW = table.Column<double>(type: "REAL", nullable: true),
                    FrequencyHz = table.Column<double>(type: "REAL", nullable: true),
                    RawPressureKpa = table.Column<double>(type: "REAL", nullable: true),
                    VacuumKpa = table.Column<double>(type: "REAL", nullable: true),
                    FlowLps = table.Column<double>(type: "REAL", nullable: true),
                    InletPowerW = table.Column<double>(type: "REAL", nullable: true),
                    InletEfficiencyPct = table.Column<double>(type: "REAL", nullable: true),
                    AmbientTempC = table.Column<double>(type: "REAL", nullable: true),
                    AmbientHumidityRh = table.Column<double>(type: "REAL", nullable: true),
                    AmbientPressureKpa = table.Column<double>(type: "REAL", nullable: true),
                    Quality = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    QualityReason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Discarded = table.Column<bool>(type: "INTEGER", nullable: false),
                    DiscardReason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SampledAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_sample", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "test_step_record",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RunRecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Step = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    StepOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    StabilityMode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    StabilityElapsedMs = table.Column<long>(type: "INTEGER", nullable: false),
                    StabilityStable = table.Column<bool>(type: "INTEGER", nullable: false),
                    StabilityTimedOut = table.Column<bool>(type: "INTEGER", nullable: false),
                    SampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AbnormalSampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_step_record", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_test_calculation_snapshot_RunRecId",
                table: "test_calculation_snapshot",
                column: "RunRecId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_device_snapshot_RunRecId",
                table: "test_device_snapshot",
                column: "RunRecId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_event_RunRecId_ElapsedMs",
                table: "test_event",
                columns: new[] { "RunRecId", "ElapsedMs" });

            migrationBuilder.CreateIndex(
                name: "IX_test_run_ModelName",
                table: "test_run",
                column: "ModelName");

            migrationBuilder.CreateIndex(
                name: "IX_test_run_Sn",
                table: "test_run",
                column: "Sn");

            migrationBuilder.CreateIndex(
                name: "IX_test_run_StartedAt",
                table: "test_run",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_test_sample_RunRecId",
                table: "test_sample",
                column: "RunRecId");

            migrationBuilder.CreateIndex(
                name: "IX_test_sample_RunRecId_Step_Sequence",
                table: "test_sample",
                columns: new[] { "RunRecId", "Step", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_test_step_record_RunRecId_Step",
                table: "test_step_record",
                columns: new[] { "RunRecId", "Step" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "test_calculation_snapshot");

            migrationBuilder.DropTable(
                name: "test_device_snapshot");

            migrationBuilder.DropTable(
                name: "test_event");

            migrationBuilder.DropTable(
                name: "test_run");

            migrationBuilder.DropTable(
                name: "test_sample");

            migrationBuilder.DropTable(
                name: "test_step_record");
        }
    }
}
