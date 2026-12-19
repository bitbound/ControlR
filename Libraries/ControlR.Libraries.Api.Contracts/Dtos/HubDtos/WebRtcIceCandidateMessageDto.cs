namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <param name="SessionId">The session the candidate belongs to.</param>
/// <param name="Candidate">
/// The candidate's <c>a=candidate</c> attribute string. Null carries the end-of-candidates
/// indication, which tells the peer no more candidates are coming.
/// </param>
/// <param name="SdpMid">The media id the candidate applies to, when the sender knows it.</param>
/// <param name="SdpMLineIndex">The media line index the candidate applies to, when the sender knows it.</param>
/// <param name="UsernameFragment">The ICE username fragment for the candidate's credentials.</param>
[MessagePackObject(keyAsPropertyName: true)]
public record WebRtcIceCandidateMessageDto(
  string SessionId,
  string? Candidate,
  string? SdpMid,
  int? SdpMLineIndex,
  string? UsernameFragment);
