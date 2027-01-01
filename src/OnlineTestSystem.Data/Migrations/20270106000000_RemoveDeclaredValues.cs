using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 完整移除申报值核查：配方表删除申报输入功率、申报吸入功率、申报吸入效率、
    /// 申报核查容差与申报值参与判定五列。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270106000000_RemoveDeclaredValues")]
    public partial class RemoveDeclaredValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // EF Core SQLite 不支持 DropColumnOperation；SQLite 3.35+ 原生支持
            // ALTER TABLE ... DROP COLUMN，直接执行 SQL 完成五列删除。
            migrationBuilder.Sql("ALTER TABLE \"vacuumset\" DROP COLUMN \"DeclaredInputPowerW\";");
            migrationBuilder.Sql("ALTER TABLE \"vacuumset\" DROP COLUMN \"DeclaredSuctionPowerW\";");
            migrationBuilder.Sql("ALTER TABLE \"vacuumset\" DROP COLUMN \"DeclaredEfficiencyPct\";");
            migrationBuilder.Sql("ALTER TABLE \"vacuumset\" DROP COLUMN \"DeclaredVerificationTolerancePct\";");
            migrationBuilder.Sql("ALTER TABLE \"vacuumset\" DROP COLUMN \"DeclaredValuesParticipateInJudgement\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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

            migrationBuilder.AddColumn<bool>(
                name: "DeclaredValuesParticipateInJudgement",
                table: "vacuumset",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }
    }
}
