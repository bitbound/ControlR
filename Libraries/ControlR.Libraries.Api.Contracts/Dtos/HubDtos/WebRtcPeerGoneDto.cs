namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Sent to a participant when its peer left the session, by disconnect or by an explicit leave.
/// <paramref name="PeerToken"/> is the surviving peer's own token, so that peer can hand it to a
/// replacement connection, which rejoins by presenting it.
/// </summary>
/// <param name="SessionId">The session the caller was in. Included because one connection may hold
/// several sessions.</param>
/// <param name="PeerToken">The surviving recipient's own token.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcPeerGoneDto(string SessionId, string? PeerToken);
