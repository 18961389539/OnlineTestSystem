using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 移除系统设置页的环境仪表启用开关：删除运行设置表的 EnableTempHumiSensor 列。
    /// 温湿度气压传感器（BDSWL）作为常驻设备参与探测与连接，是否启用由配方环境数据要求决定。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270108010000_RemoveTempHumiEnableSwitch")]
    public partial class RemoveTempHumiEnableSwitch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // EF Core SQLite 不支持 DropColumnOperation；SQLite 3.35+ 原生支持
            // ALTER TABLE ... DROP COLUMN，直接执行 SQL 完成删除。
            migrationBuilder.Sql("ALTER TABLE \"runtime_settings\" DROP COLUMN \"EnableTempHumiSensor\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EnableTempHumiSensor",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }
    }
}
