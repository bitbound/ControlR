using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
  /// <inheritdoc />
  public partial class InstallerKeyUsedCount : Migration
  {
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
      migrationBuilder.AddColumn<int>(
        name: "UsedCount",
        table: "AgentInstallerKeys",
        type: "integer",
        nullable: false,
        defaultValue: 0);

      // Count distinct devices, not rows. Every attempt used to consume a use, so one device can
      // hold several rows for one key, and the allowance now limits devices. Rows already purged are
      // unrecoverable, which makes the seeded value a lower bound.
      migrationBuilder.Sql("""
        UPDATE "AgentInstallerKeys" AS k
        SET "UsedCount" = (
          SELECT COUNT(DISTINCT u."DeviceId")::integer
          FROM "AgentInstallerKeyUsages" AS u
          WHERE u."AgentInstallerKeyId" = k."Id"
        );
        """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
      migrationBuilder.DropColumn(
        name: "UsedCount",
        table: "AgentInstallerKeys");
    }
  }
}