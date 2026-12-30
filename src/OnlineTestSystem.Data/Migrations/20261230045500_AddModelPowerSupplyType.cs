using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 配方新增供电类型列（0 = 交流供电，1 = 直流供电），默认 0 保持老配方行为不变。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261230045500_AddModelPowerSupplyType")]
    public partial class AddModelPowerSupplyType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PowerSupplyType",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PowerSupplyType",
                table: "vacuumset");
        }
    }
}
