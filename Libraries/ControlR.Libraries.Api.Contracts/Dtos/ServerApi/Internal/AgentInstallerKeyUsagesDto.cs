namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

public record AgentInstallerKeyUsagesDto(
  IReadOnlyList<AgentInstallerKeyUsageDto> Items,
  int? HistoryDays,
  int Page,
  int PageSize,
  int TotalItems);
