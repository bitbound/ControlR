namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// A joiner the customer must approve. <c>ViewerId</c> is the key the app queues and retires the
/// prompt by, and the server looks the viewer up by it. <c>ConsentNonce</c> is minted with the viewer
/// row and travels back on the answer so a stale approval cannot activate a different peer. The two
/// are one-to-one and live and die with the row, so the nonce never disagrees with the viewer id for
/// a prompt still pending.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record AssistConsentRequestedDto(
  Guid SessionId,
  Guid ViewerId,
  string ViewerDisplayName,
  string? ViewerEmail,
  Guid ConsentNonce);
