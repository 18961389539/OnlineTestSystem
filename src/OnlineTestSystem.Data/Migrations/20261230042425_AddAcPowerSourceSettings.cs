using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAcPowerSourceSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ComAcPowerSource",
                table: "runtime_settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "COM6");

            migrationBuilder.AddColumn<bool>(
                name: "EnableAcPowerSource",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ComAcPowerSource",
                table: "runtime_settings");

            migrationBuilder.DropColumn(
                name: "EnableAcPowerSource",
                table: "runtime_settings");
        }
    }
}
