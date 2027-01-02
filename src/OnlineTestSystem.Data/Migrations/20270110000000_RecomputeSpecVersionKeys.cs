using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OnlineTestSystem.Data.Db;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 规格版本键口径升级（v2）：新的版本键纳入分步限值/判定项、孔径、标定档/箱型、
    /// 试验电压、算法口径与稳定参数。旧记录里缓存的 SpecVersionKey 仍是旧键，
    /// 会让「按规格版本下钻」匹配不到新计算出的版本，因此清空派生列，
    /// 由后台 TestRecordIndexBackfillService 按新口径重算（不改动任何业务数据）。
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20270110000000_RecomputeSpecVersionKeys")]
    public partial class RecomputeSpecVersionKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE \"testrecord\" SET \"SpecVersionKey\" = NULL, \"MeasuredItemMask\" = NULL, \"NgItemMask\" = NULL;");

            // 回填状态表可能尚未创建（很老的库）：建表后清掉完成标记，让后台回填重新扫描。
            migrationBuilder.Sql(
                "CREATE TABLE IF NOT EXISTS \"backfill_state\" (" +
                "\"TaskKey\" TEXT NOT NULL CONSTRAINT \"PK_backfill_state\" PRIMARY KEY," +
                "\"Processed\" INTEGER NOT NULL," +
                "\"Total\" INTEGER NOT NULL," +
                "\"LastRecId\" TEXT NULL," +
                "\"IsCompleted\" INTEGER NOT NULL," +
                "\"UpdatedAt\" TEXT NOT NULL);");
            migrationBuilder.Sql("DELETE FROM \"backfill_state\" WHERE \"TaskKey\" = 'testrecord-index';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 派生列，无需回滚；下次保存/回填会按当前口径重算。
        }
    }
}
