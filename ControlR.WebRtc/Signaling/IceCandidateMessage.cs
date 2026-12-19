namespace ControlR.WebRtc.Signaling;

public sealed record IceCandidateMessage
{
  public required string SessionId { get; init; }
  public required RTCIceCandidate Candidate { get; init; }
}
