using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPowerSupplySettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ComPowerSupply",
                table: "runtime_settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "COM5");

            migrationBuilder.AddColumn<bool>(
                name: "EnablePowerSupply",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "PowerSupplyProtocol",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ComPowerSupply",
                table: "runtime_settings");

            migrationBuilder.DropColumn(
                name: "EnablePowerSupply",
                table: "runtime_settings");

            migrationBuilder.DropColumn(
                name: "PowerSupplyProtocol",
                table: "runtime_settings");
        }
    }
}
