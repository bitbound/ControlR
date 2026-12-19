using ControlR.Libraries.Api.Contracts.Hubs.Clients;

namespace ControlR.Web.Client.Services;

public class WebRtcSessionHubClient(IMessenger messenger) : IWebRtcSessionHubClient
{
  private readonly IMessenger _messenger = messenger;

  public Task PeerGone(WebRtcPeerGoneDto dto) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcPeerGoneDto>(dto));

  public Task ReceiveIceCandidate(WebRtcIceCandidateMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcIceCandidateMessageDto>(message));

  public Task ReceiveSdpAnswer(WebRtcSdpMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcSdpMessageDto>(message));

  public Task ReceiveSdpOffer(WebRtcSdpMessageDto message) =>
    _messenger.Send(new DtoReceivedMessage<WebRtcSdpMessageDto>(message));
}
