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
                name: "ClaimExpiresAt",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "ClaimToken",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "ClaimedBy",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "IntervalMinutes",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "CompletedCount",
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

            migrationBuilder.DropColumn(
                name: "TimedOut",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "TimeoutSeconds",
                table: "ScriptSchedules");

            migrationBuilder.AddColumn<int>(
                name: "RepeatInterval",
                table: "ScriptSchedules",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "CustomerId",
                table: "ScriptScheduleTargets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CatchUpMissedRuns",
                table: "ScriptSchedules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RequireAllTargetKinds",
                table: "ScriptSchedules",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StartAt",
                table: "ScriptSchedules",
                type: "timestamp without time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "ScriptSchedules",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "WeekDays",
                table: "ScriptSchedules",
                type: "integer",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Reason",
                table: "ScriptRunResults",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "DeviceName",
                table: "ScriptRunResults",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Deadline",
                table: "ScriptRunResults",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TimeoutSeconds",
                table: "ScriptDefinitions",
                type: "integer",
                nullable: false,
                defaultValue: 120);

            migrationBuilder.CreateIndex(
                name: "IX_ScriptScheduleTargets_CustomerId",
                table: "ScriptScheduleTargets",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults",
                columns: new[] { "Status", "Deadline" },
                filter: "\"Status\" IN (9, 10)");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_Customers_CustomerId",
                table: "ScriptScheduleTargets",
                column: "CustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_Customers_CustomerId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropIndex(
                name: "IX_ScriptScheduleTargets_CustomerId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "CustomerId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropColumn(
                name: "CatchUpMissedRuns",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "RequireAllTargetKinds",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "StartAt",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "WeekDays",
                table: "ScriptSchedules");

            migrationBuilder.DropColumn(
                name: "Deadline",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "TimeoutSeconds",
                table: "ScriptDefinitions");

            migrationBuilder.DropColumn(
                name: "RepeatInterval",
                table: "ScriptSchedules");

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
                name: "IntervalMinutes",
                table: "ScriptSchedules",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TimeoutSeconds",
                table: "ScriptSchedules",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CompletedCount",
                table: "ScriptRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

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

            migrationBuilder.AlterColumn<string>(
                name: "Reason",
                table: "ScriptRunResults",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "DeviceName",
                table: "ScriptRunResults",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TimedOut",
                table: "ScriptRunResults",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }
    }
}
