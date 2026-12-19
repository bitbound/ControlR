namespace ControlR.WebRtc.Signaling;

public sealed record SdpMessage
{
  public required string SessionId { get; init; }
  public required RTCSessionDescription Description { get; init; }
}
