namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

/// <summary>
/// One row of the audit log list. The before and after snapshots are deliberately absent, because a
/// page of rows would otherwise carry every script body it recorded. Read them from the detail route.
/// </summary>
public record AuditLogDto(
  Guid Id,
  string ActionType,
  string ActorPrincipalType,
  Guid? ActorPrincipalId,
  string TargetType,
  Guid? TargetId,
  Guid? OwningTenantId,
  string? IpAddress,
  DateTimeOffset CreatedAt);
