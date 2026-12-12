namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

public class AuditLogsResponseDto
{
  public IReadOnlyList<AuditLogDto> Items { get; init; } = [];

  public int TotalItems { get; init; }
}