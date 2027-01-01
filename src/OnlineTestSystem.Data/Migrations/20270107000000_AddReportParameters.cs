using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 报表参数（机型级）：配方表与测试记录表各新增电机型号、产品名称、产品型号三列。
    /// 对应老程序 ConditionSet.ini [CONDITION] MODELNAME / SERIALNO / SAMPLENO
    /// 与 APRecHead.MotorModel / ProductName / ProductModel。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270107000000_AddReportParameters")]
    public partial class AddReportParameters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MotorModel",
                table: "vacuumset",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProductName",
                table: "vacuumset",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProductModel",
                table: "vacuumset",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "MotorModel",
                table: "testrecord",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProductName",
                table: "testrecord",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProductModel",
                table: "testrecord",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "MotorModel", table: "vacuumset");
            migrationBuilder.DropColumn(name: "ProductName", table: "vacuumset");
            migrationBuilder.DropColumn(name: "ProductModel", table: "vacuumset");
            migrationBuilder.DropColumn(name: "MotorModel", table: "testrecord");
            migrationBuilder.DropColumn(name: "ProductName", table: "testrecord");
            migrationBuilder.DropColumn(name: "ProductModel", table: "testrecord");
        }
    }
}
