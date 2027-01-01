using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 统一标定系数：移除 Amend3a / Amend3b 两套标定档（旧版程序不按电压分档）。
    /// 若旧库还没有 Default 行，按当前全局试验电压从 Amend3a / Amend3b 中复制一套到 Default；
    /// 旧行保留用于历史快照/追溯，不再参与测试。新库由 DatabaseInitializer 直接播种 Default。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270102010000_UnifyCalibrationProfile")]
    public partial class UnifyCalibrationProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "calibration_profiles" (
                    "ProfileKey", "KP2", "KEta", "KOpenQ", "KOpenCur", "KOpenPow", "KShutH", "KRpm",
                    "StandardVoltage", "HoleFactorsJson", "CertificateNo", "CalibratedAt", "ValidUntil",
                    "Laboratory", "StandardDeviceModel", "StandardDeviceSerialNumber", "UncertaintyPct")
                SELECT
                    'Default', "KP2", "KEta", "KOpenQ", "KOpenCur", "KOpenPow", "KShutH", "KRpm",
                    "StandardVoltage", "HoleFactorsJson", "CertificateNo", "CalibratedAt", "ValidUntil",
                    "Laboratory", "StandardDeviceModel", "StandardDeviceSerialNumber", "UncertaintyPct"
                FROM "calibration_profiles"
                WHERE "ProfileKey" = (
                        CASE
                            WHEN COALESCE((SELECT "TestVoltage" FROM "runtime_settings" ORDER BY "Id" LIMIT 1), 220) <= 150
                                THEN 'Amend3b'
                            ELSE 'Amend3a'
                        END)
                  AND NOT EXISTS (SELECT 1 FROM "calibration_profiles" WHERE "ProfileKey" = 'Default')
                LIMIT 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 数据迁移不可逆：保留 Default 行，避免降级时丢失用户已保存的统一标定系数。
        }
    }
}
