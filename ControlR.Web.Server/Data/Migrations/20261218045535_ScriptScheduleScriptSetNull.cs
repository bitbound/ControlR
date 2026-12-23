using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScriptScheduleScriptSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules");

            migrationBuilder.AlterColumn<Guid>(
                name: "ScriptId",
                table: "ScriptSchedules",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fails while any schedule carries a null ScriptId, which is the state a script delete
            // leaves behind. Those rows have to be given a script or removed before this runs.
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules");

            migrationBuilder.AlterColumn<Guid>(
                name: "ScriptId",
                table: "ScriptSchedules",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
