using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnlineTestSystem.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTestRecordQueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_testrecord_AddTime",
                table: "testrecord");

            migrationBuilder.AlterColumn<string>(
                name: "TestValue",
                table: "testrecord",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                collation: "NOCASE",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 10);

            migrationBuilder.AlterColumn<string>(
                name: "Sn",
                table: "testrecord",
                type: "TEXT",
                maxLength: 45,
                nullable: false,
                collation: "NOCASE",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 45);

            migrationBuilder.AlterColumn<string>(
                name: "ModelName",
                table: "testrecord",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                collation: "NOCASE",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 50);

            migrationBuilder.AddColumn<int>(
                name: "MeasuredItemMask",
                table: "testrecord",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NgItemMask",
                table: "testrecord",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SpecVersionKey",
                table: "testrecord",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_AddTime_RecId",
                table: "testrecord",
                columns: new[] { "AddTime", "RecId" });

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_TestValue",
                table: "testrecord",
                column: "TestValue");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_testrecord_AddTime_RecId",
                table: "testrecord");

            migrationBuilder.DropIndex(
                name: "IX_testrecord_TestValue",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "MeasuredItemMask",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "NgItemMask",
                table: "testrecord");

            migrationBuilder.DropColumn(
                name: "SpecVersionKey",
                table: "testrecord");

            migrationBuilder.AlterColumn<string>(
                name: "TestValue",
                table: "testrecord",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 10,
                oldCollation: "NOCASE");

            migrationBuilder.AlterColumn<string>(
                name: "Sn",
                table: "testrecord",
                type: "TEXT",
                maxLength: 45,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 45,
                oldCollation: "NOCASE");

            migrationBuilder.AlterColumn<string>(
                name: "ModelName",
                table: "testrecord",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 50,
                oldCollation: "NOCASE");

            migrationBuilder.CreateIndex(
                name: "IX_testrecord_AddTime",
                table: "testrecord",
                column: "AddTime");
        }
    }
}
