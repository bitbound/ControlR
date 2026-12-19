namespace ControlR.WebRtc.PeerConnection;

// The configuration of an `RTCPeerConnection`. Each entry matches one item of the ControlR
// ice-servers response, so a client can map the response items straight in.
public sealed record RTCConfiguration
{
  public IReadOnlyList<RTCIceServer> IceServers { get; init; } = [];

  // Loopback host candidates let two peers on one host connect without a relay. RFC 8445
  // recommends against advertising them elsewhere, so they are opt-in.
  public bool IncludeLoopbackCandidates { get; init; }
}
