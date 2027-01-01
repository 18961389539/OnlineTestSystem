using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 待机产品接入检测自动开测全局开关：运行设置增加 EnableStandbyProductDetection，默认关闭。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270105000000_AddStandbyProductDetection")]
    public partial class AddStandbyProductDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EnableStandbyProductDetection",
                table: "runtime_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "EnableStandbyProductDetection", table: "runtime_settings");
        }
    }
}
