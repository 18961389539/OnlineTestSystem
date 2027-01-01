using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 按旧程序口径把统一标定档拆成箱型标定档：
    /// BoxB = IEC62885-2（B 箱），BoxA = ASTM F558（A 箱）。
    /// 旧库优先从 Amend3a→BoxB、Amend3b→BoxA 复制（保持当年 3a/3b 差异），
    /// 没有对应 Amend 行时回退 Default；旧行保留仅作历史追溯，不再参与新测试。
    /// 配方箱型选择仍存在既有 CalibrationProfileKey 列（BoxB/BoxA），无需改表结构。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270102030000_SplitCalibrationByBox")]
    public partial class SplitCalibrationByBox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (string boxKey in new[] { "BoxB", "BoxA" })
            {
                string sourcePreference = boxKey == "BoxB"
                    ? "WHEN \"ProfileKey\" = 'Amend3a' THEN 0 WHEN \"ProfileKey\" = 'Default' THEN 1 ELSE 2"
                    : "WHEN \"ProfileKey\" = 'Amend3b' THEN 0 WHEN \"ProfileKey\" = 'Default' THEN 1 ELSE 2";
                string allowedSources = boxKey == "BoxB"
                    ? "'Amend3a', 'Default'"
                    : "'Amend3b', 'Default'";

                migrationBuilder.Sql($"""
                    INSERT INTO "calibration_profiles" (
                        "ProfileKey", "KP2", "KEta", "KOpenQ", "KOpenCur", "KOpenPow", "KShutH", "KRpm",
                        "StandardVoltage", "HoleFactorsJson", "CertificateNo", "CalibratedAt", "ValidUntil",
                        "Laboratory", "StandardDeviceModel", "StandardDeviceSerialNumber", "UncertaintyPct")
                    SELECT
                        '{boxKey}', "KP2", "KEta", "KOpenQ", "KOpenCur", "KOpenPow", "KShutH", "KRpm",
                        "StandardVoltage", "HoleFactorsJson", "CertificateNo", "CalibratedAt", "ValidUntil",
                        "Laboratory", "StandardDeviceModel", "StandardDeviceSerialNumber", "UncertaintyPct"
                    FROM "calibration_profiles"
                    WHERE "ProfileKey" = (
                            SELECT "ProfileKey" FROM "calibration_profiles"
                            WHERE "ProfileKey" IN ({allowedSources})
                            ORDER BY CASE {sourcePreference} END, "Id"
                            LIMIT 1)
                      AND NOT EXISTS (SELECT 1 FROM "calibration_profiles" WHERE "ProfileKey" = '{boxKey}')
                    LIMIT 1;
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 数据迁移不可逆：保留 BoxB/BoxA 行，避免降级丢失按箱型配置的标定系数。
        }
    }
}
