namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// The customer's answer to one consent prompt. <c>ViewerId</c> and <c>ConsentNonce</c> are both
/// server-issued, and both must come back unchanged so the answer reaches that viewer's pending prompt
/// and no other.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record RespondToAssistConsentRequestDto(
  Guid SessionId,
  Guid ViewerId,
  bool Approved,
  Guid ConsentNonce);
