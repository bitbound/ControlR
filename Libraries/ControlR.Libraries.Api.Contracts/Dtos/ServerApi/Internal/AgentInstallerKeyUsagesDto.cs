namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

public record AgentInstallerKeyUsagesDto(
  IReadOnlyList<AgentInstallerKeyUsageDto> Items,
  // The history window the server applied, or null when it returned every usage it still stores.
  int? HistoryDays);
