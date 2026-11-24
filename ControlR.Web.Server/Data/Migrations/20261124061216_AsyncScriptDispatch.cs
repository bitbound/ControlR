using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AsyncScriptDispatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TimeoutSeconds",
                table: "ScriptSchedules");

            migrationBuilder.AddColumn<bool>(
                name: "CatchUpMissedRuns",
                table: "ScriptSchedules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DispatchCompleted",
                table: "ScriptRuns",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Deadline",
                table: "ScriptRunResults",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExecutionId",
                table: "ScriptRunResults",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TimeoutSeconds",
                table: "ScriptDefinitions",
                type: "integer",
                nullable: false,
                defaultValue: 120);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_ExecutionId",
                table: "ScriptRunResults",
                column: "ExecutionId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults",
                columns: new[] { "Status", "Deadline" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScriptRunResults_ExecutionId",
                table: "ScriptRunResults");

            migrationBuilder.DropIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "CatchUpMissedRuns",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "DispatchCompleted",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "Deadline",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "ExecutionId",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "TimeoutSeconds",
                table: "ScriptDefinitions");

            migrationBuilder.AddColumn<int>(
                name: "TimeoutSeconds",
                table: "ScriptSchedules",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }
    }
}
