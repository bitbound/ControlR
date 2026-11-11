namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;

[MessagePackObject(keyAsPropertyName: true)]
public record PwshCancelRequestDto(Guid ExecutionId);
