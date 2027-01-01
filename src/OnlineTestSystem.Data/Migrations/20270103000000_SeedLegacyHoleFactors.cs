using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 老程序对齐：升级上来的 BoxA/BoxB 标定档若还没有孔径真空度系数表，回填旧 holes.cfg 默认表
    /// （B 箱 HKB：50→1.37 … 6.5→0.993、全闭→1；A 箱 HKA：旧英寸孔径转 mm，系数全 1）。
    /// 已有配置（非空 HoleFactorsJson）不覆盖。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270103000000_SeedLegacyHoleFactors")]
    public partial class SeedLegacyHoleFactors : Migration
    {
        private const string BoxBJson =
            """[{"HoleSizeMm":0,"Factor":1},{"HoleSizeMm":6.5,"Factor":0.993},{"HoleSizeMm":10,"Factor":1.016},{"HoleSizeMm":13,"Factor":1.027},{"HoleSizeMm":16,"Factor":1.062},{"HoleSizeMm":19,"Factor":1.109},{"HoleSizeMm":23,"Factor":1.182},{"HoleSizeMm":30,"Factor":1.291},{"HoleSizeMm":40,"Factor":1.128},{"HoleSizeMm":50,"Factor":1.37}]""";

        private const string BoxAJson =
            """[{"HoleSizeMm":0,"Factor":1},{"HoleSizeMm":6.35,"Factor":1},{"HoleSizeMm":9.525,"Factor":1},{"HoleSizeMm":12.7,"Factor":1},{"HoleSizeMm":15.875,"Factor":1},{"HoleSizeMm":19.05,"Factor":1},{"HoleSizeMm":22.225,"Factor":1},{"HoleSizeMm":25.4,"Factor":1},{"HoleSizeMm":28.575,"Factor":1},{"HoleSizeMm":31.75,"Factor":1},{"HoleSizeMm":34.925,"Factor":1},{"HoleSizeMm":38.1,"Factor":1},{"HoleSizeMm":44.45,"Factor":1},{"HoleSizeMm":50.8,"Factor":1},{"HoleSizeMm":57.15,"Factor":1},{"HoleSizeMm":63.5,"Factor":1}]""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                UPDATE "calibration_profiles"
                SET "HoleFactorsJson" = '{{BoxBJson}}'
                WHERE "ProfileKey" = 'BoxB' AND ("HoleFactorsJson" IS NULL OR "HoleFactorsJson" = '');
                """);
            migrationBuilder.Sql($$"""
                UPDATE "calibration_profiles"
                SET "HoleFactorsJson" = '{{BoxAJson}}'
                WHERE "ProfileKey" = 'BoxA' AND ("HoleFactorsJson" IS NULL OR "HoleFactorsJson" = '');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 数据回填不可逆：不删除用户/默认孔径系数表。
        }
    }
}
