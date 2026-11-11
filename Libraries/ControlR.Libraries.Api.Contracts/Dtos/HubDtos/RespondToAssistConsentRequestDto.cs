namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

[MessagePackObject(keyAsPropertyName: true)]
public record RespondToAssistConsentRequestDto(
  Guid SessionId,
  Guid ViewerId,
  bool Approved,
  Guid ConsentNonce = default);
