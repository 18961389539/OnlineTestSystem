using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDataQualitySampling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DataQualityFlags",
                table: "test_sample",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "ProcessedCurrentA",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedFlowLps",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedFrequencyHz",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedInletEfficiencyPct",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedPowerW",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedPressureKpa",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedVacuumKpa",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProcessedVoltageV",
                table: "test_sample",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DataQualityJson",
                table: "test_calculation_snapshot",
                type: "TEXT",
                maxLength: 32000,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DataQualityFlags",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedCurrentA",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedFlowLps",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedFrequencyHz",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedInletEfficiencyPct",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedPowerW",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedPressureKpa",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedVacuumKpa",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "ProcessedVoltageV",
                table: "test_sample");

            migrationBuilder.DropColumn(
                name: "DataQualityJson",
                table: "test_calculation_snapshot");
        }
    }
}
