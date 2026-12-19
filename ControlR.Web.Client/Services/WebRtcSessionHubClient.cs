using ControlR.Libraries.Api.Contracts.Hubs.Clients;

namespace ControlR.Web.Client.Services;

public class WebRtcSessionHubClient(IMessenger messenger) : IWebRtcSessionHubClient
{
  private readonly IMessenger _messenger = messenger;

  public Task PeerGone(WebRtcPeerGoneDto dto) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcPeerGoneDto>(dto));

  public Task ReceiveIceCandidate(WebRtcIceCandidateMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcIceCandidateMessageDto>(message));

  // Both events would otherwise land as the same DtoReceivedMessage<WebRtcSdpMessageDto>. The hub
  // accepted only a case-insensitive match to the method name, so the channel decides the kind and
  // the case is normalized here for ordinal comparison by subscribers.
  public Task ReceiveSdpAnswer(WebRtcSdpMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcSdpMessageDto>(message with { Type = "answer" }));

  public Task ReceiveSdpOffer(WebRtcSdpMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcSdpMessageDto>(message with { Type = "offer" }));
}
