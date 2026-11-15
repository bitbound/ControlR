using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddScriptOwnershipAndDeleteBehaviors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptDefinitions_ScriptFolders_FolderId",
                table: "ScriptDefinitions");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptFolders_ScriptFolders_ParentId",
                table: "ScriptFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules");

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "ScriptFolders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "ScriptDefinitions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptFolders_OwnerUserId",
                table: "ScriptFolders",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptDefinitions_OwnerUserId",
                table: "ScriptDefinitions",
                column: "OwnerUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                table: "ScriptDefinitions",
                column: "OwnerUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptDefinitions_ScriptFolders_FolderId",
                table: "ScriptDefinitions",
                column: "FolderId",
                principalTable: "ScriptFolders",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                table: "ScriptFolders",
                column: "OwnerUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptFolders_ScriptFolders_ParentId",
                table: "ScriptFolders",
                column: "ParentId",
                principalTable: "ScriptFolders",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptDefinitions_AspNetUsers_OwnerUserId",
                table: "ScriptDefinitions");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptDefinitions_ScriptFolders_FolderId",
                table: "ScriptDefinitions");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptFolders_AspNetUsers_OwnerUserId",
                table: "ScriptFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptFolders_ScriptFolders_ParentId",
                table: "ScriptFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules");

            migrationBuilder.DropIndex(
                name: "IX_ScriptFolders_OwnerUserId",
                table: "ScriptFolders");

            migrationBuilder.DropIndex(
                name: "IX_ScriptDefinitions_OwnerUserId",
                table: "ScriptDefinitions");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "ScriptFolders");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "ScriptDefinitions");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptDefinitions_ScriptFolders_FolderId",
                table: "ScriptDefinitions",
                column: "FolderId",
                principalTable: "ScriptFolders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptFolders_ScriptFolders_ParentId",
                table: "ScriptFolders",
                column: "ParentId",
                principalTable: "ScriptFolders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptSchedules_ScriptDefinitions_ScriptId",
                table: "ScriptSchedules",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
