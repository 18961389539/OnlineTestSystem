using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStartGuardParameters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BarcodePattern",
                table: "vacuumset",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "PowerOffResetCurrentA",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.05);

            migrationBuilder.AddColumn<int>(
                name: "StartCurrentHoldMs",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 250);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BarcodePattern",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "PowerOffResetCurrentA",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "StartCurrentHoldMs",
                table: "vacuumset");
        }
    }
}
