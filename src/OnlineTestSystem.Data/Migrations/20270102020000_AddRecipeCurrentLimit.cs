using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 配方恢复程控电源限流字段 CurrentLimitA（A）。
    /// 存量配方按生效供电类型回填设备最大电流：直流/电池产品 20 A，交流 30 A；
    /// 之后新配方默认也取设备最大值，可在配方页修改但不得超过设备最大值。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270102020000_AddRecipeCurrentLimit")]
    public partial class AddRecipeCurrentLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "CurrentLimitA",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.Sql("""
                UPDATE "vacuumset"
                SET "CurrentLimitA" = CASE
                    WHEN "PowerSupplyType" = 1 OR "IsBatteryProduct" = 1 THEN 20.0
                    ELSE 30.0
                END
                WHERE "CurrentLimitA" <= 0 OR "CurrentLimitA" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "CurrentLimitA", table: "vacuumset");
        }
    }
}
