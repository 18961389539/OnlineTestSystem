using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 标定档新增按孔板直径配置的真空度修正系数表（JSON 数组）。
    /// 空串表示未配置：全闭孔沿用 KShutH，其他孔径按 1.0。
    /// </summary>
    public partial class AddCalibrationHoleFactors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HoleFactorsJson",
                table: "calibration_profiles",
                type: "TEXT",
                maxLength: 2000,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HoleFactorsJson",
                table: "calibration_profiles");
        }
    }
}
