using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChangeScriptOwnerDeleteToCascade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                table: "ScriptDefinitions");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                table: "ScriptFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                table: "ScriptDefinitions",
                column: "OwnerUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                table: "ScriptFolders",
                column: "OwnerUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Schema-only rollback. It restores the prior SetNull owner behavior, which promotes a
            // deleted user's personal library into the tenant library, and it cannot bring back rows
            // the Up cascade already removed. Revert the AppDb model in the same step, and restore
            // data from backup if any was lost.
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                table: "ScriptDefinitions");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                table: "ScriptFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                table: "ScriptDefinitions",
                column: "OwnerUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                table: "ScriptFolders",
                column: "OwnerUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id");
        }
    }
}
