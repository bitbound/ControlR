namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;

[MessagePackObject(keyAsPropertyName: true)]
public record PwshExecuteRequestDto(
  string Command,
  int TimeoutSeconds,
  Guid ExecutionId);
