namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// The technician's cancel of one pending consent prompt. <c>ConsentNonce</c> is required and must be
/// the value the server minted at join. A cancel that omits it matches no pending row and does nothing.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record CancelAssistConsentRequestDto(
  Guid SessionId,
  Guid ViewerId,
  Guid ConsentNonce);
