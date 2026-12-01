using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInstallerKeyRevocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AgentInstallerKeyId",
                table: "Devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoDelete",
                table: "AgentInstallerKeys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RevokeAutoUninstalls",
                table: "AgentInstallerKeys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RevokeBlocksAuth",
                table: "AgentInstallerKeys",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RevokedAt",
                table: "AgentInstallerKeys",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevokedReason",
                table: "AgentInstallerKeys",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Devices_AgentInstallerKeyId",
                table: "Devices",
                column: "AgentInstallerKeyId");

            migrationBuilder.AddForeignKey(
                name: "FK_Devices_AgentInstallerKeys_AgentInstallerKeyId",
                table: "Devices",
                column: "AgentInstallerKeyId",
                principalTable: "AgentInstallerKeys",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Devices_AgentInstallerKeys_AgentInstallerKeyId",
                table: "Devices");

            migrationBuilder.DropIndex(
                name: "IX_Devices_AgentInstallerKeyId",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "AgentInstallerKeyId",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "AutoDelete",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokeAutoUninstalls",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokeBlocksAuth",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokedAt",
                table: "AgentInstallerKeys");

            migrationBuilder.DropColumn(
                name: "RevokedReason",
                table: "AgentInstallerKeys");
        }
    }
}
