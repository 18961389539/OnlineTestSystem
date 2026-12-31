using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 移除配方中的频率容差与限流配置：频率不再按配方容差判定，
    /// 限流改由供电控制器按设备类型取固定安全上限。
    /// </summary>
    public partial class RemoveRecipeFrequencyToleranceAndCurrentLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CurrentLimitA",
                table: "vacuumset");

            migrationBuilder.DropColumn(
                name: "FrequencyTolerancePct",
                table: "vacuumset");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "CurrentLimitA",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "FrequencyTolerancePct",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 1.0);
        }
    }
}
