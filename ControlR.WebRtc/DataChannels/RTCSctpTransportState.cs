namespace ControlR.WebRtc.DataChannels;

// The states of the W3C RTCSctpTransport, which the specification spells connecting, connected,
// and closed.
public enum RTCSctpTransportState
{
  Connecting,
  Connected,
  Closed,
}
