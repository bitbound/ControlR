namespace ControlR.WebRtc.Sctp;

// The PR-SCTP service one user message travels with. RFC 3758 section 4.1 defines timed
// reliability and RFC 7496 section 3.1 the limited retransmissions policy. The default value is
// the reliable service of RFC 9260.
internal readonly record struct SctpReliabilityPolicy
{
  public static SctpReliabilityPolicy Reliable => default;

  // RFC 3758 section 4.1 measures the lifetime from the moment the message reaches the stack.
  public TimeSpan? Lifetime { get; init; }

  // RFC 7496 section 3.1 counts both fast and timer based retransmissions.
  public uint? MaximumRetransmissions { get; init; }

  public bool IsReliable => Lifetime is null && MaximumRetransmissions is null;
}
