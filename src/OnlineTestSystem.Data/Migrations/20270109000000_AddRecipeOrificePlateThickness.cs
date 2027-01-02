using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 配方新增孔板厚度 OrificePlateThicknessMm（mm）。
    /// 存量配方回填默认 2.0 mm，与老程序固定使用的孔板厚度一致，升级后数值口径不变。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270109000000_AddRecipeOrificePlateThickness")]
    public partial class AddRecipeOrificePlateThickness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "OrificePlateThicknessMm",
                table: "vacuumset",
                type: "REAL",
                nullable: false,
                defaultValue: 2.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE \"vacuumset\" DROP COLUMN \"OrificePlateThicknessMm\";");
        }
    }
}
