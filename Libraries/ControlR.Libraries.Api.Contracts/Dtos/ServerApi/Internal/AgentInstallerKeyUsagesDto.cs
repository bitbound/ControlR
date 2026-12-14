namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

public record AgentInstallerKeyUsagesDto(
  IReadOnlyList<AgentInstallerKeyUsageDto> Items,
  // The history window the server applied, or null when retention is disabled.
  int? HistoryDays,
  int Page,
  int PageSize,
  int TotalItems);
