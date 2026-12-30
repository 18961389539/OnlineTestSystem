using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddExportEfficiencyPct : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 数值效率列：老记录保持 NULL，由 EfficiencyMigrationAuditor 严格审计后回填，
            // 歧义字符串（例如 1,234）不猜测，单独列出待人工核查。
            migrationBuilder.AddColumn<double>(
                name: "ExportEfficiencyPct",
                table: "testrecord",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExportEfficiencyPct",
                table: "testrecord");
        }
    }
}
