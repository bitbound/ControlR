using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Libraries.Api.Contracts.Hubs;

/// <summary>
/// Session-scoped relay that introduces two peers and conveys their SDP and trickle ICE between
/// them. The relay never decrypts or interprets the descriptions; it only refuses oversized or
/// misshapen ones. Each method reaches only the caller's one peer, so a third party sharing the
/// session id cannot siphon fingerprints or credentials.
/// </summary>
public interface IWebRtcSessionHub
{
  /// <summary>
  /// Adds the caller to a session. The first joiner creates it and gets the token it hands to its
  /// peer out of band; a later joiner must present that token. The return value is the caller's own
  /// token, which it forwards to whoever it wants as its peer. A token belongs to a participant,
  /// not to the session, so a peer that loses its connection rejoins by presenting the surviving
  /// peer's token. <see cref="Clients.IWebRtcSessionHubClient.PeerGone"/> delivers that token to
  /// the survivor as <see cref="Dtos.HubDtos.WebRtcPeerGoneDto.OwnToken"/>. Both peers should
  /// forward their own token before any drop.
  /// </summary>
  Task<HubResult<string>> JoinWebRtcSession(JoinWebRtcSessionRequestDto request);

  /// <summary>
  /// Removes the caller from a session. The session's peers are independent of the connection, so
  /// an abrupt disconnect is equivalent; this method exists for a deliberate, early exit.
  /// </summary>
  Task<HubResult> LeaveWebRtcSession(LeaveWebRtcSessionRequestDto request);

  /// <summary>
  /// Relays one trickle ICE candidate to the peer. A null candidate carries the end-of-candidates
  /// indication.
  /// </summary>
  Task<HubResult> SendIceCandidate(WebRtcIceCandidateMessageDto message);

  /// <summary>
  /// Relays an answer to the peer. The message's type must be "answer".
  /// </summary>
  Task<HubResult> SendSdpAnswer(WebRtcSdpMessageDto message);

  /// <summary>
  /// Relays an offer to the peer. The message's type must be "offer".
  /// </summary>
  Task<HubResult> SendSdpOffer(WebRtcSdpMessageDto message);
}
