namespace ControlR.WebRtc.PeerConnection;

// The W3C connection state, minus `deleted`, which only exists to serve ICE restart, and minus
// `disconnected`, which needs consent freshness to detect a silent peer.
public enum RTCPeerConnectionState
{
  New,
  Connecting,
  Connected,
  Failed,
  Closed,
}
