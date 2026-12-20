namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Sent to a participant when its peer left the session, by disconnect or by an explicit leave.
/// </summary>
/// <param name="SessionId">The session the caller was in. Included because one connection may hold
/// several sessions.</param>
/// <param name="OwnToken">The recipient's own token, which a replacement connection must present to
/// take the departed peer's slot.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcPeerGoneDto(string SessionId, string? OwnToken);
