using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyCompat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DcSeriesMultiplier",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "DcVoltageThreshold",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "SupplyMode",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "UnitIsCfm",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "UnitIsLiterPerSec",
                table: "vacuumset");

            migrationBuilder.AddColumn<int>(
                name: "FlowUnit",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FlowUnit",
                table: "vacuumset");

            migrationBuilder.AddColumn<bool>(
                name: "UnitIsLiterPerSec",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "UnitIsCfm",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SupplyMode",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "DcVoltageThreshold",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "DcSeriesMultiplier",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }
    }
}
