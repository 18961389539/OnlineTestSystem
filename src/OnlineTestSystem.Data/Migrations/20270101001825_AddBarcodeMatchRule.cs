using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 配方新增 SN 子串比对开关与判定字符串：启用扫码时要求 SN 包含指定连续字符串才允许启动测试。
    /// </summary>
    public partial class AddBarcodeMatchRule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "BarcodeMatchEnabled",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "BarcodeMatchText",
                table: "vacuumset",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BarcodeMatchEnabled",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "BarcodeMatchText",
                table: "vacuumset");
        }
    }
}
