using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SimplifyScriptScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClaimExpiresAt",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "ClaimToken",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "ClaimedBy",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "CompletedCount",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "DispatchCompleted",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "FailedCount",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "FinishedAt",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "ScheduleClaimToken",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "SkippedCount",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "ScriptRuns");

            migrationBuilder.DropColumn(
                name: "TotalTargets",
                table: "ScriptRuns");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClaimExpiresAt",
                table: "ScriptSchedules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ClaimToken",
                table: "ScriptSchedules",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "ClaimedBy",
                table: "ScriptSchedules",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CompletedCount",
                table: "ScriptRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "DispatchCompleted",
                table: "ScriptRuns",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "FailedCount",
                table: "ScriptRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FinishedAt",
                table: "ScriptRuns",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ScheduleClaimToken",
                table: "ScriptRuns",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "SkippedCount",
                table: "ScriptRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "ScriptRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalTargets",
                table: "ScriptRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }
    }
}
