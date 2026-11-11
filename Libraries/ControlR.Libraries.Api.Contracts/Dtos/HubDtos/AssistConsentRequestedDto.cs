namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

[MessagePackObject(keyAsPropertyName: true)]
public record AssistConsentRequestedDto(
  Guid SessionId,
  Guid ViewerId,
  string ViewerDisplayName,
  string? ViewerEmail,
  Guid ConsentNonce);
