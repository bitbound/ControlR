using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
  /// <inheritdoc />
  public partial class InstallerKeyUsageAudit : Migration
  {
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
      migrationBuilder.DropForeignKey(
        name: "FK_AgentInstallerKeyUsages_AgentInstallerKeys_AgentInstallerKe~",
        table: "AgentInstallerKeyUsages");

      migrationBuilder.AlterColumn<Guid>(
        name: "AgentInstallerKeyId",
        table: "AgentInstallerKeyUsages",
        type: "uuid",
        nullable: true,
        oldClrType: typeof(Guid),
        oldType: "uuid");

      migrationBuilder.AddColumn<string>(
        name: "DeviceAlias",
        table: "AgentInstallerKeyUsages",
        type: "character varying(100)",
        maxLength: 100,
        nullable: true);

      migrationBuilder.AddColumn<string>(
        name: "DeviceName",
        table: "AgentInstallerKeyUsages",
        type: "character varying(100)",
        maxLength: 100,
        nullable: true);

      migrationBuilder.AddForeignKey(
        name: "FK_AgentInstallerKeyUsages_AgentInstallerKeys_AgentInstallerKe~",
        table: "AgentInstallerKeyUsages",
        column: "AgentInstallerKeyId",
        principalTable: "AgentInstallerKeys",
        principalColumn: "Id",
        onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
      // Rows whose key was deleted carry a null link, and the NOT NULL restore below fails while they exist.
      migrationBuilder.Sql("DELETE FROM \"AgentInstallerKeyUsages\" WHERE \"AgentInstallerKeyId\" IS NULL;");

      migrationBuilder.DropForeignKey(
        name: "FK_AgentInstallerKeyUsages_AgentInstallerKeys_AgentInstallerKe~",
        table: "AgentInstallerKeyUsages");

      migrationBuilder.DropColumn(
        name: "DeviceAlias",
        table: "AgentInstallerKeyUsages");

      migrationBuilder.DropColumn(
        name: "DeviceName",
        table: "AgentInstallerKeyUsages");

      migrationBuilder.AlterColumn<Guid>(
        name: "AgentInstallerKeyId",
        table: "AgentInstallerKeyUsages",
        type: "uuid",
        nullable: false,
        defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
        oldClrType: typeof(Guid),
        oldType: "uuid",
        oldNullable: true);

      migrationBuilder.AddForeignKey(
        name: "FK_AgentInstallerKeyUsages_AgentInstallerKeys_AgentInstallerKe~",
        table: "AgentInstallerKeyUsages",
        column: "AgentInstallerKeyId",
        principalTable: "AgentInstallerKeys",
        principalColumn: "Id",
        onDelete: ReferentialAction.Cascade);
    }
  }
}
