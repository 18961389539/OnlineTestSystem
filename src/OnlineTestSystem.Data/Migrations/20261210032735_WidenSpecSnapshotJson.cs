using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <summary>
    /// 把 testrecord.SpecSnapshotJson 的模型长度从 512 放宽到 4000。
    ///
    /// SQLite 的 TEXT 不携带长度约束，列类型没有变化，因此 Up/Down 都是空操作 ——
    /// 这条迁移存在的意义是让迁移历史与模型快照保持同步，避免后续 `migrations add`
    /// 反复生成同一处差异。数据内容本身不需要迁移：v2 老记录的 JSON 仍然可读，
    /// 缺少 StepLimits 时由 SpecSnapshot.HasStepLimits 判断并回退到整机限值。
    /// </summary>
    public partial class WidenSpecSnapshotJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
