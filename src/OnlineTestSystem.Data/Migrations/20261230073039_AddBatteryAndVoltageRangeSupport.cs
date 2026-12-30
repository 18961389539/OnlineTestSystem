using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBatteryAndVoltageRangeSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DeclaredValuesParticipateInJudgement",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsBatteryProduct",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "RatedVoltageMax",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "RatedVoltageMin",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeclaredValuesParticipateInJudgement",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "IsBatteryProduct",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "RatedVoltageMax",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "RatedVoltageMin",
                table: "vacuumset");
        }
    }
}
