namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// The customer's answer to one consent prompt. <c>ViewerId</c> is the server-issued key that
/// correlates the answer to a single viewer, and it is required. An assist app that predates it sends
/// no such key, which MessagePack decodes as <c>Guid.Empty</c>. The hub rejects that as an out-of-date
/// app rather than letting it read as a stale prompt. <c>ConsentNonce</c> guards the row against a
/// stale answer.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record RespondToAssistConsentRequestDto(
  Guid SessionId,
  Guid ViewerId,
  bool Approved,
  Guid ConsentNonce = default);
