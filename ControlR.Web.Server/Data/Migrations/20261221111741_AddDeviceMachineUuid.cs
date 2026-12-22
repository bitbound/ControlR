using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceMachineUuid : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MachineUuid",
                table: "Devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MachineUuidSource",
                table: "Devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "LocalIpV6",
                table: "Devices",
                type: "character varying(45)",
                maxLength: 45,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(39)",
                oldMaxLength: 39);

            migrationBuilder.AlterColumn<string>(
                name: "PublicIpV6",
                table: "Devices",
                type: "character varying(45)",
                maxLength: 45,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(39)",
                oldMaxLength: 39);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MachineUuid",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "MachineUuidSource",
                table: "Devices");

            migrationBuilder.AlterColumn<string>(
                name: "LocalIpV6",
                table: "Devices",
                type: "character varying(39)",
                maxLength: 39,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(45)",
                oldMaxLength: 45);

            migrationBuilder.AlterColumn<string>(
                name: "PublicIpV6",
                table: "Devices",
                type: "character varying(39)",
                maxLength: 39,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(45)",
                oldMaxLength: 45);
        }
    }
}
