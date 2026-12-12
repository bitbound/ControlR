using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlR.Web.Server.Data.Migrations
{
  /// <inheritdoc />
  public partial class RenameAuthorizationChangeLogsToAuditLogs : Migration
  {
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
      // The scaffolder emits a drop and create here, because it matches entities by type name and
      // cannot see that AuditLog is the renamed AuthorizationChangeLog. That would destroy every
      // audit row, so the rename is written out instead.
      migrationBuilder.RenameTable(
        name: "AuthorizationChangeLogs",
        newName: "AuditLogs");

      migrationBuilder.RenameIndex(
        name: "IX_AuthorizationChangeLogs_ActorPrincipalId",
        table: "AuditLogs",
        newName: "IX_AuditLogs_ActorPrincipalId");

      migrationBuilder.RenameIndex(
        name: "IX_AuthorizationChangeLogs_CreatedAt",
        table: "AuditLogs",
        newName: "IX_AuditLogs_CreatedAt");

      migrationBuilder.RenameIndex(
        name: "IX_AuthorizationChangeLogs_OwningTenantId",
        table: "AuditLogs",
        newName: "IX_AuditLogs_OwningTenantId");

      migrationBuilder.RenameIndex(
        name: "IX_AuthorizationChangeLogs_TargetId",
        table: "AuditLogs",
        newName: "IX_AuditLogs_TargetId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
      migrationBuilder.RenameTable(
        name: "AuditLogs",
        newName: "AuthorizationChangeLogs");

      migrationBuilder.RenameIndex(
        name: "IX_AuditLogs_ActorPrincipalId",
        table: "AuthorizationChangeLogs",
        newName: "IX_AuthorizationChangeLogs_ActorPrincipalId");

      migrationBuilder.RenameIndex(
        name: "IX_AuditLogs_CreatedAt",
        table: "AuthorizationChangeLogs",
        newName: "IX_AuthorizationChangeLogs_CreatedAt");

      migrationBuilder.RenameIndex(
        name: "IX_AuditLogs_OwningTenantId",
        table: "AuthorizationChangeLogs",
        newName: "IX_AuthorizationChangeLogs_OwningTenantId");

      migrationBuilder.RenameIndex(
        name: "IX_AuditLogs_TargetId",
        table: "AuthorizationChangeLogs",
        newName: "IX_AuthorizationChangeLogs_TargetId");
    }
  }
}
