namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

[MessagePackObject(keyAsPropertyName: true)]
public record AssistConsentRespondedDto(
  Guid SessionId,
  Guid ViewerId,
  bool Approved,
  string? AccessToken,
  AssistConsentRespondedReason? Reason = null);
