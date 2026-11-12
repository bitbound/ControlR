using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ConfigureScriptScheduleDeleteBehaviors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptRunResults_Devices_DeviceId",
                table: "ScriptRunResults");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_DeviceGroups_DeviceGroupId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_Devices_DeviceId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_Tags_TagId",
                table: "ScriptScheduleTargets");

            migrationBuilder.AlterColumn<Guid>(
                name: "DeviceId",
                table: "ScriptRunResults",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "DeviceName",
                table: "ScriptRunResults",
                type: "text",
                nullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptRunResults_Devices_DeviceId",
                table: "ScriptRunResults",
                column: "DeviceId",
                principalTable: "Devices",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_DeviceGroups_DeviceGroupId",
                table: "ScriptScheduleTargets",
                column: "DeviceGroupId",
                principalTable: "DeviceGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_Devices_DeviceId",
                table: "ScriptScheduleTargets",
                column: "DeviceId",
                principalTable: "Devices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_Tags_TagId",
                table: "ScriptScheduleTargets",
                column: "TagId",
                principalTable: "Tags",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScriptRunResults_Devices_DeviceId",
                table: "ScriptRunResults");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_DeviceGroups_DeviceGroupId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_Devices_DeviceId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropForeignKey(
                name: "FK_ScriptScheduleTargets_Tags_TagId",
                table: "ScriptScheduleTargets");

            migrationBuilder.DropColumn(
                name: "DeviceName",
                table: "ScriptRunResults");

            migrationBuilder.AlterColumn<Guid>(
                name: "DeviceId",
                table: "ScriptRunResults",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptRunResults_Devices_DeviceId",
                table: "ScriptRunResults",
                column: "DeviceId",
                principalTable: "Devices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_DeviceGroups_DeviceGroupId",
                table: "ScriptScheduleTargets",
                column: "DeviceGroupId",
                principalTable: "DeviceGroups",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_Devices_DeviceId",
                table: "ScriptScheduleTargets",
                column: "DeviceId",
                principalTable: "Devices",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_ScriptScheduleTargets_Tags_TagId",
                table: "ScriptScheduleTargets",
                column: "TagId",
                principalTable: "Tags",
                principalColumn: "Id");
        }
    }
}
