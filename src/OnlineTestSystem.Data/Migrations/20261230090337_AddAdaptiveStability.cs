using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAdaptiveStability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AdaptiveMaxWaitMs",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000);

            migrationBuilder.AddColumn<int>(
                name: "AdaptiveMinWaitMs",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1000);

            migrationBuilder.AddColumn<double>(
                name: "AdaptivePowerFluctuationPct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 1.0);

            migrationBuilder.AddColumn<int>(
                name: "AdaptiveSamplingIntervalMs",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 150);

            migrationBuilder.AddColumn<bool>(
                name: "AdaptiveStabilityEnabled",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AdaptiveStabilitySteps",
                table: "vacuumset",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "AdaptiveStableWindows",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<double>(
                name: "AdaptiveVacuumFluctuationPct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.5);

            migrationBuilder.AddColumn<int>(
                name: "AdaptiveWindowSize",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AdaptiveMaxWaitMs",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveMinWaitMs",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptivePowerFluctuationPct",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveSamplingIntervalMs",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveStabilityEnabled",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveStabilitySteps",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveStableWindows",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveVacuumFluctuationPct",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "AdaptiveWindowSize",
                table: "vacuumset");
        }
    }
}
