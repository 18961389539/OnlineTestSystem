using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 多孔全曲线对齐老程序：记录增加 MaxP2Cal / MaxFlowCal / CurvePointsJson，
    /// 配方增加 UseMaxRecord（老程序最大值直接取实测最大记录开关）。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270104000000_AddLegacyCurveFields")]
    public partial class AddLegacyCurveFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "MaxP2Cal",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "MaxFlowCal",
                table: "testrecord",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "CurvePointsJson",
                table: "testrecord",
                type: "TEXT",
                maxLength: 8000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "UseMaxRecord",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "MaxP2Cal", table: "testrecord");
            migrationBuilder.DropColumn(name: "MaxFlowCal", table: "testrecord");
            migrationBuilder.DropColumn(name: "CurvePointsJson", table: "testrecord");
            migrationBuilder.DropColumn(name: "UseMaxRecord", table: "vacuumset");
        }
    }
}
