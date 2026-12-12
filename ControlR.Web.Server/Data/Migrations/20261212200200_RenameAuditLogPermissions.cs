using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
  /// <inheritdoc />
  public partial class RenameAuditLogPermissions : Migration
  {
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
      // The permission name is the value stored on every grant row, so renaming the constant has to
      // rewrite the rows. No model-level operation expresses a rename of stored data.
      migrationBuilder.Sql(
        """
        UPDATE "PermissionAssignments" SET "PermissionName" = 'tenant.audit-logs.read' WHERE "PermissionName" = 'tenant.authorization-logs.read';
        UPDATE "PermissionAssignments" SET "PermissionName" = 'server.audit-logs.read' WHERE "PermissionName" = 'server.authorization-logs.read';
        """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
      migrationBuilder.Sql(
        """
        UPDATE "PermissionAssignments" SET "PermissionName" = 'tenant.authorization-logs.read' WHERE "PermissionName" = 'tenant.audit-logs.read';
        UPDATE "PermissionAssignments" SET "PermissionName" = 'server.authorization-logs.read' WHERE "PermissionName" = 'server.audit-logs.read';
        """);
    }
  }
}
