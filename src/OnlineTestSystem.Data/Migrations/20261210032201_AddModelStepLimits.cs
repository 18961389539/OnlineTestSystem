using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddModelStepLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "model_step_limits",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ModelId = table.Column<int>(type: "INTEGER", nullable: false),
                    Step = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    PowerLo = table.Column<double>(type: "REAL", nullable: false),
                    PowerHi = table.Column<double>(type: "REAL", nullable: false),
                    CurLo = table.Column<double>(type: "REAL", nullable: false),
                    CurHi = table.Column<double>(type: "REAL", nullable: false),
                    QLo = table.Column<double>(type: "REAL", nullable: false),
                    QHi = table.Column<double>(type: "REAL", nullable: false),
                    VacLo = table.Column<double>(type: "REAL", nullable: false),
                    VacHi = table.Column<double>(type: "REAL", nullable: false),
                    P2Lo = table.Column<double>(type: "REAL", nullable: false),
                    P2Hi = table.Column<double>(type: "REAL", nullable: false),
                    EfficLo = table.Column<double>(type: "REAL", nullable: false),
                    EfficHi = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_model_step_limits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_model_step_limits_vacuumset_ModelId",
                        column: x => x.ModelId,
                        principalTable: "vacuumset",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_model_step_limits_ModelId_Step",
                table: "model_step_limits",
                columns: new[] { "ModelId", "Step" },
                unique: true);

            // v2 → v3 数据回填：老库里限值是整机一套，升级后先给每个步骤复制同一份，
            // 行为与升级前完全一致；现场再按实际孔板逐档调整。
            // 只回填已存在的机型，新建机型由 DatabaseInitializer 的幂等补齐负责。
            foreach (var step in new[] { "Open", "Eta1", "Eta2", "Eta3", "Vac" })
            {
                migrationBuilder.Sql($"""
                    INSERT INTO "model_step_limits"
                        ("ModelId", "Step", "PowerLo", "PowerHi", "CurLo", "CurHi",
                         "QLo", "QHi", "VacLo", "VacHi", "P2Lo", "P2Hi", "EfficLo", "EfficHi")
                    SELECT "Id", '{step}', "OpenPowerLo", "OpenPowerHi", "OpenCurLo", "OpenCurHi",
                           "QLo", "QHi", "VacuumLo", "VacuumHi", "P2Lo", "P2Hi", "EfficLo", "EfficHi"
                    FROM "vacuumset";
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "model_step_limits");
        }
    }
}
