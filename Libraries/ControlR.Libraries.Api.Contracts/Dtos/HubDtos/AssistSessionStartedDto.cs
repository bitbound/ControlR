namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

[MessagePackObject(keyAsPropertyName: true)]
public record AssistSessionStartedDto(
  Guid SessionId,
  Guid ViewerId,
  string AccessToken,
  string ViewerDisplayName,
  string? ViewerEmail);
