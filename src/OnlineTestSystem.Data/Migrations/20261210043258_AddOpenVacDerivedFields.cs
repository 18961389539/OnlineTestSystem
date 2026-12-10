using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOpenVacDerivedFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "TestOpenEta",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestOpenP2",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestOpenVac",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestVacCurrent",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestVacEta",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestVacP2",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestVacPower",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "TestVacQ",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TestOpenEta",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestOpenP2",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestOpenVac",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestVacCurrent",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestVacEta",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestVacP2",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestVacPower",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "TestVacQ",
                table: "testrecord");
        }
    }
}
