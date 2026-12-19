namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">The session the description belongs to.</param>
/// <param name="Type">
/// The SDP type, matched against the method it is sent with: "offer" for
/// <see cref="ControlR.Libraries.Api.Contracts.Hubs.IWebRtcSessionHub.SendSdpOfferAsync"/>,
/// "answer" for
/// <see cref="ControlR.Libraries.Api.Contracts.Hubs.IWebRtcSessionHub.SendSdpAnswerAsync"/>.
/// </param>
/// <param name="Sdp">The session description body.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcSdpMessageDto(string SessionId, string Type, string Sdp);
