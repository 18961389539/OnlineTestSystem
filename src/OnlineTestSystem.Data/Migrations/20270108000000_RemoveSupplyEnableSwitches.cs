using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 移除系统设置页的电源启用开关：删除运行设置表中的 EnablePowerSupply / EnableAcPowerSource 两列。
    /// 直流电源与交流变频电源均为常驻设备，供电类型由配方决定。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270108000000_RemoveSupplyEnableSwitches")]
    public partial class RemoveSupplyEnableSwitches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // EF Core SQLite 不支持 DropColumnOperation；SQLite 3.35+ 原生支持
            // ALTER TABLE ... DROP COLUMN，直接执行 SQL 完成两列删除。
            migrationBuilder.Sql("ALTER TABLE \"runtime_settings\" DROP COLUMN \"EnablePowerSupply\";");
            migrationBuilder.Sql("ALTER TABLE \"runtime_settings\" DROP COLUMN \"EnableAcPowerSource\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EnablePowerSupply",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "EnableAcPowerSource",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }
    }
}
