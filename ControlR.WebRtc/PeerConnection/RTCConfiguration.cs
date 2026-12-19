namespace ControlR.WebRtc.PeerConnection;

// The configuration of an `RTCPeerConnection`. The shape matches what the ControlR ice-servers
// endpoint returns, so a client can feed the response straight in.
public sealed record RTCConfiguration
{
  public IReadOnlyList<RTCIceServer> IceServers { get; init; } = [];

  // Loopback host candidates let two peers on one host connect without a relay. RFC 8445
  // recommends against advertising them elsewhere, so they are opt-in.
  public bool IncludeLoopbackCandidates { get; init; }
}
