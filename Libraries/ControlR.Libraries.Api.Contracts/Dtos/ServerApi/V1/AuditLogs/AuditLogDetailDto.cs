namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

/// <summary>
/// One audit log entry with its before and after snapshots. Script bodies are stored in those
/// snapshots, so the audit log read permissions carry the right to see them.
/// </summary>
public record AuditLogDetailDto(
  Guid Id,
  string ActionType,
  string ActorPrincipalType,
  Guid? ActorPrincipalId,
  string TargetType,
  Guid? TargetId,
  Guid? OwningTenantId,
  string? IpAddress,
  string? CorrelationId,
  DateTimeOffset CreatedAt,
  string? BeforeJson,
  string? AfterJson);
