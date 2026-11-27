using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class BoundScriptRunResultColumnsAndDropTimedOut : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults");

            migrationBuilder.DropColumn(
                name: "TimedOut",
                table: "ScriptRunResults");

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

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults",
                columns: new[] { "Status", "Deadline" },
                filter: "\"Status\" IN (9, 10)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults");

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

            migrationBuilder.CreateIndex(
                name: "IX_ScriptRunResults_Status_Deadline",
                table: "ScriptRunResults",
                columns: new[] { "Status", "Deadline" });
        }
    }
}
