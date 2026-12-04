using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "calibration_profiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProfileKey = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    KP2 = table.Column<double>(type: "REAL", nullable: false),
                    KEta = table.Column<double>(type: "REAL", nullable: false),
                    KOpenQ = table.Column<double>(type: "REAL", nullable: false),
                    KOpenCur = table.Column<double>(type: "REAL", nullable: false),
                    KOpenPow = table.Column<double>(type: "REAL", nullable: false),
                    KShutH = table.Column<double>(type: "REAL", nullable: false),
                    KRpm = table.Column<double>(type: "REAL", nullable: false),
                    StandardVoltage = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calibration_profiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "password",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PasswordValue = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_password", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "runtime_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ActiveModelName = table.Column<string>(type: "TEXT", nullable: false),
                    EnableOpenTest = table.Column<bool>(type: "INTEGER", nullable: false),
                    EnableEta1Test = table.Column<bool>(type: "INTEGER", nullable: false),
                    EnableEta2Test = table.Column<bool>(type: "INTEGER", nullable: false),
                    EnableEta3Test = table.Column<bool>(type: "INTEGER", nullable: false),
                    EnableVacTest = table.Column<bool>(type: "INTEGER", nullable: false),
                    Com4I4D = table.Column<string>(type: "TEXT", nullable: false),
                    Com218A = table.Column<string>(type: "TEXT", nullable: false),
                    Com871XC = table.Column<string>(type: "TEXT", nullable: false),
                    ComDwsp = table.Column<string>(type: "TEXT", nullable: false),
                    UseMockHardware = table.Column<bool>(type: "INTEGER", nullable: false),
                    EnableTempHumiSensor = table.Column<bool>(type: "INTEGER", nullable: false),
                    DefaultTempC = table.Column<double>(type: "REAL", nullable: false),
                    DefaultHumidityRh = table.Column<double>(type: "REAL", nullable: false),
                    DefaultPressureKpa = table.Column<double>(type: "REAL", nullable: false),
                    LegacyDivideMaxHBy3 = table.Column<bool>(type: "INTEGER", nullable: false),
                    DcVoltageThreshold = table.Column<double>(type: "REAL", nullable: false),
                    DcSeriesMultiplier = table.Column<double>(type: "REAL", nullable: false),
                    Language = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_runtime_settings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "shift_statistics",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SerialNumber = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false),
                    TotalNum = table.Column<int>(type: "INTEGER", nullable: false),
                    OkNum = table.Column<int>(type: "INTEGER", nullable: false),
                    NgNum = table.Column<int>(type: "INTEGER", nullable: false),
                    OkPercent = table.Column<double>(type: "REAL", nullable: false),
                    UseSn = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shift_statistics", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "testrecord",
                columns: table => new
                {
                    RecId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false),
                    ModelName = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    LineNum = table.Column<int>(type: "INTEGER", nullable: false),
                    TestOpenPower = table.Column<double>(type: "REAL", nullable: false),
                    TestQ = table.Column<double>(type: "REAL", nullable: false),
                    TestOpenCurrent = table.Column<double>(type: "REAL", nullable: false),
                    Rpm = table.Column<int>(type: "INTEGER", nullable: false),
                    TestVacuum = table.Column<double>(type: "REAL", nullable: false),
                    TestP2 = table.Column<double>(type: "REAL", nullable: false),
                    TestEta = table.Column<double>(type: "REAL", nullable: false),
                    TestP22 = table.Column<double>(type: "REAL", nullable: false),
                    TestEta2 = table.Column<double>(type: "REAL", nullable: false),
                    TestP3 = table.Column<double>(type: "REAL", nullable: false),
                    TestEta3 = table.Column<double>(type: "REAL", nullable: false),
                    ExportP = table.Column<double>(type: "REAL", nullable: false),
                    ExportEta = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false),
                    TestValue = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    AddTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    TestPow1 = table.Column<double>(type: "REAL", nullable: false),
                    TestPow2 = table.Column<double>(type: "REAL", nullable: false),
                    TestPow3 = table.Column<double>(type: "REAL", nullable: false),
                    TestCur1 = table.Column<double>(type: "REAL", nullable: false),
                    TestCur2 = table.Column<double>(type: "REAL", nullable: false),
                    TestCur3 = table.Column<double>(type: "REAL", nullable: false),
                    TestQ1 = table.Column<double>(type: "REAL", nullable: false),
                    TestQ2 = table.Column<double>(type: "REAL", nullable: false),
                    TestQ3 = table.Column<double>(type: "REAL", nullable: false),
                    TestVacuum1 = table.Column<double>(type: "REAL", nullable: false),
                    TestVacuum2 = table.Column<double>(type: "REAL", nullable: false),
                    TestVacuum3 = table.Column<double>(type: "REAL", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_testrecord", x => x.RecId);
                });

            migrationBuilder.CreateTable(
                name: "vacuumset",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ModelName = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    LineNum = table.Column<int>(type: "INTEGER", nullable: false),
                    OpenPowerHi = table.Column<double>(type: "REAL", nullable: false),
                    OpenPowerLo = table.Column<double>(type: "REAL", nullable: false),
                    QHi = table.Column<double>(type: "REAL", nullable: false),
                    QLo = table.Column<double>(type: "REAL", nullable: false),
                    EfficHi = table.Column<double>(type: "REAL", nullable: false),
                    EfficLo = table.Column<double>(type: "REAL", nullable: false),
                    P2Hi = table.Column<double>(type: "REAL", nullable: false),
                    P2Lo = table.Column<double>(type: "REAL", nullable: false),
                    VacuumHi = table.Column<double>(type: "REAL", nullable: false),
                    VacuumLo = table.Column<double>(type: "REAL", nullable: false),
                    P3Hi = table.Column<double>(type: "REAL", nullable: false),
                    P3Lo = table.Column<double>(type: "REAL", nullable: false),
                    OpenCurHi = table.Column<double>(type: "REAL", nullable: false),
                    OpenCurLo = table.Column<double>(type: "REAL", nullable: false),
                    PHosize = table.Column<double>(type: "REAL", nullable: false),
                    PHosize2 = table.Column<double>(type: "REAL", nullable: false),
                    PHosize3 = table.Column<double>(type: "REAL", nullable: false),
                    OpenHosize = table.Column<double>(type: "REAL", nullable: false),
                    QTime = table.Column<int>(type: "INTEGER", nullable: false),
                    EtaTime = table.Column<int>(type: "INTEGER", nullable: false),
                    EtaTime2 = table.Column<int>(type: "INTEGER", nullable: false),
                    EtaTime3 = table.Column<int>(type: "INTEGER", nullable: false),
                    VacTime = table.Column<int>(type: "INTEGER", nullable: false),
                    RotateVol = table.Column<double>(type: "REAL", nullable: false),
                    UnitIsLiterPerSec = table.Column<bool>(type: "INTEGER", nullable: false),
                    NgTime = table.Column<int>(type: "INTEGER", nullable: false),
                    AddTime = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vacuumset", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_calibration_profiles_ProfileKey",
                table: "calibration_profiles",
                column: "ProfileKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_AddTime",
                table: "testrecord",
                column: "AddTime");

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_ModelName",
                table: "testrecord",
                column: "ModelName");

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_Sn",
                table: "testrecord",
                column: "Sn");

            migrationBuilder.CreateIndex(
                name: "IX_vacuumset_ModelName",
                table: "vacuumset",
                column: "ModelName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calibration_profiles");

            migrationBuilder.DropTable(
                name: "password");

            migrationBuilder.DropTable(
                name: "runtime_settings");

            migrationBuilder.DropTable(
                name: "shift_statistics");

            migrationBuilder.DropTable(
                name: "testrecord");

            migrationBuilder.DropTable(
                name: "vacuumset");
        }
    }
}
