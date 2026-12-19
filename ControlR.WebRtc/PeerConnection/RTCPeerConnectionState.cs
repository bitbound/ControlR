namespace ControlR.WebRtc.PeerConnection;

// The W3C connection state, minus `deleted`, which only exists to serve ICE restart.
public enum RTCPeerConnectionState
{
  New,
  Connecting,
  Connected,
  Disconnected,
  Failed,
  Closed,
}
