using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScriptPullDispatchModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CatchUpMissedRuns",
                table: "ScriptSchedules");

            migrationBuilder.AddColumn<Guid>(
                name: "ScriptId",
                table: "ScriptRuns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScriptContent",
                table: "ScriptRunResults",
                type: "character varying(262144)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TimeoutSeconds",
                table: "ScriptRunResults",
                type: "integer",
                nullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptRuns_ScriptDefinitions_ScriptId",
                table: "ScriptRuns",
                column: "ScriptId",
                principalTable: "ScriptDefinitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRuns_ScriptId",
                table: "ScriptRuns",
                column: "ScriptId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScriptRuns_ScriptId",
                table: "ScriptRuns");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptRuns_ScriptDefinitions_ScriptId",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "ScriptId",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "ScriptContent",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "TimeoutSeconds",
                table: "ScriptRunResults");

            migrationBuilder.AddColumn<bool>(
                name: "CatchUpMissedRuns",
                table: "ScriptSchedules",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }
    }
}
