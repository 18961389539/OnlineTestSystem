using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEnvironmentPolicyAndRanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EnvironmentRequirementMode",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "EnvTempMinC",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 5.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvTempMaxC",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 35.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvHumidityMinRh",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 10.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvHumidityMaxRh",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 80.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvPressureMinKpa",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 95.0);

            migrationBuilder.AddColumn<double>(
                name: "EnvPressureMaxKpa",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 107.0);

            migrationBuilder.AddColumn<int>(
                name: "EnvironmentProcessingPolicy",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "EnvironmentRequirementMode", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvTempMinC", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvTempMaxC", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvHumidityMinRh", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvHumidityMaxRh", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvPressureMinKpa", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvPressureMaxKpa", table: "vacuumset");
            migrationBuilder.DropColumn(name: "EnvironmentProcessingPolicy", table: "runtime_settings");
        }
    }
}
