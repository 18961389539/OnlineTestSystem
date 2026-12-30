using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 欧标 / 国标 / 美标支持：
    /// · 配方新增适用标准、额定频率、电压/频率容差、限流、供电方式；
    /// · 风量单位在旧 UnitIsLiterPerSec 基础上新增 UnitIsCfm（CFM 美标单位），
    ///   老列保持不动，老库/老配置包无需回填即可保持原单位；
    /// · 配方新增欧标申报值核查字段；
    /// · 测试记录新增标准代码与美标空气瓦特列，老记录默认 CN。
    /// </summary>
    public partial class AddStandardsSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Standard",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "UnitIsCfm",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "RatedFrequencyHz",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 50.0);

            migrationBuilder.AddColumn<double>(
                name: "VoltageTolerancePct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 1.0);

            migrationBuilder.AddColumn<double>(
                name: "FrequencyTolerancePct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 1.0);

            migrationBuilder.AddColumn<double>(
                name: "CurrentLimitA",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<int>(
                name: "SupplyMode",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "DeclaredInputPowerW",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "DeclaredSuctionPowerW",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "DeclaredEfficiencyPct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "DeclaredVerificationTolerancePct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 10.0);

            migrationBuilder.AddColumn<string>(
                name: "Standard",
                table: "testrecord",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                defaultValue: "CN");

            migrationBuilder.AddColumn<double>(
                name: "ExportAirWatts",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "Standard", table: "vacuumset");
            migrationBuilder.DropColumn(name: "UnitIsCfm", table: "vacuumset");
            migrationBuilder.DropColumn(name: "RatedFrequencyHz", table: "vacuumset");
            migrationBuilder.DropColumn(name: "VoltageTolerancePct", table: "vacuumset");
            migrationBuilder.DropColumn(name: "FrequencyTolerancePct", table: "vacuumset");
            migrationBuilder.DropColumn(name: "CurrentLimitA", table: "vacuumset");
            migrationBuilder.DropColumn(name: "SupplyMode", table: "vacuumset");
            migrationBuilder.DropColumn(name: "DeclaredInputPowerW", table: "vacuumset");
            migrationBuilder.DropColumn(name: "DeclaredSuctionPowerW", table: "vacuumset");
            migrationBuilder.DropColumn(name: "DeclaredEfficiencyPct", table: "vacuumset");
            migrationBuilder.DropColumn(name: "DeclaredVerificationTolerancePct", table: "vacuumset");
            migrationBuilder.DropColumn(name: "Standard", table: "testrecord");
            migrationBuilder.DropColumn(name: "ExportAirWatts", table: "testrecord");
        }
    }
}
