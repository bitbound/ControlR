using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddScriptOwnerToUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScriptFolders_TenantId_ParentId_Name",
                table: "ScriptFolders");

            migrationBuilder.DropIndex(
                name: "IX_ScriptDefinitions_TenantId_FolderId_Name",
                table: "ScriptDefinitions");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptFolders_TenantId_ParentId_Name_OwnerUserId",
                table: "ScriptFolders",
                columns: new[] { "TenantId", "ParentId", "Name", "OwnerUserId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptDefinitions_TenantId_FolderId_Name_OwnerUserId",
                table: "ScriptDefinitions",
                columns: new[] { "TenantId", "FolderId", "Name", "OwnerUserId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScriptFolders_TenantId_ParentId_Name_OwnerUserId",
                table: "ScriptFolders");

            migrationBuilder.DropIndex(
                name: "IX_ScriptDefinitions_TenantId_FolderId_Name_OwnerUserId",
                table: "ScriptDefinitions");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptFolders_TenantId_ParentId_Name",
                table: "ScriptFolders",
                columns: new[] { "TenantId", "ParentId", "Name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptDefinitions_TenantId_FolderId_Name",
                table: "ScriptDefinitions",
                columns: new[] { "TenantId", "FolderId", "Name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
