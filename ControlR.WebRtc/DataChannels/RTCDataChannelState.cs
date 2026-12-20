namespace ControlR.WebRtc.DataChannels;

// The states of the W3C RTCDataChannel, which the specification spells connecting, open, closing,
// and closed.
public enum RTCDataChannelState
{
  Connecting,
  Open,
  Closing,
  Closed,
}
