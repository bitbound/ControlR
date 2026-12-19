namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Sent to a participant when its peer left the session, by disconnect or by an explicit leave.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcPeerGoneDto(string SessionId);
