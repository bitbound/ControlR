using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Libraries.Api.Contracts.Hubs.Clients;

public interface IWebRtcSessionHubClient
{
  /// <summary>
  /// The peer left this session. The session id is included because one connection may hold
  /// several sessions.
  /// </summary>
  Task PeerGone(WebRtcPeerGoneDto dto);
  Task ReceiveIceCandidate(WebRtcIceCandidateMessageDto message);
  Task ReceiveSdpAnswer(WebRtcSdpMessageDto message);
  Task ReceiveSdpOffer(WebRtcSdpMessageDto message);
}
