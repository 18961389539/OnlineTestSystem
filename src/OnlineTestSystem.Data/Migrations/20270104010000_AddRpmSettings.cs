using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 转速采集对齐老程序：运行设置增加 EnableRpmSensor（老 ConditionSet.ini [RPM] VALUE）
    /// 与 ComRpm（老 ComPara.ini [COMPORT] SDD4040）。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270104010000_AddRpmSettings")]
    public partial class AddRpmSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EnableRpmSensor",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ComRpm",
                table: "runtime_settings",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "EnableRpmSensor", table: "runtime_settings");
            migrationBuilder.DropColumn(name: "ComRpm", table: "runtime_settings");
        }
    }
}
