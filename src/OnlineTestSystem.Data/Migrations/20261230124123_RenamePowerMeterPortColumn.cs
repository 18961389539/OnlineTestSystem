using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 电参数仪型号由 871XC 统一为 ZWD415，端口列同步改名（保留已有端口值）。
    /// </summary>
    public partial class RenamePowerMeterPortColumn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "Com871XC",
                newName: "ComZWD415",
                table: "runtime_settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ComZWD415",
                newName: "Com871XC",
                table: "runtime_settings");
        }
    }
}
