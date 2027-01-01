using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 全局电压设置（沿用旧版 AirPerformanceTestSystem 口径）：
    /// 试验电压 RATEVOLTAGE、启动电压差阈值 VolDiffer、直流补偿 DCVCompensation、直流小数位 DCVDecimalPlaces。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270102000000_AddLegacyVoltageSettings")]
    public partial class AddLegacyVoltageSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "TestVoltage",
                table: "runtime_settings",
                type: "REAL",
                nullable: false,
                defaultValue: 220.0);

            migrationBuilder.AddColumn<double>(
                name: "VoltageDifferenceLimitV",
                table: "runtime_settings",
                type: "REAL",
                nullable: false,
                defaultValue: 5.0);

            migrationBuilder.AddColumn<double>(
                name: "DcVoltageCompensation",
                table: "runtime_settings",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<int>(
                name: "DcVoltageDecimalPlaces",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "TestVoltage", table: "runtime_settings");
            migrationBuilder.DropColumn(name: "VoltageDifferenceLimitV", table: "runtime_settings");
            migrationBuilder.DropColumn(name: "DcVoltageCompensation", table: "runtime_settings");
            migrationBuilder.DropColumn(name: "DcVoltageDecimalPlaces", table: "runtime_settings");
        }
    }
}
