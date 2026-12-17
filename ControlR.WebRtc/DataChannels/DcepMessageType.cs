namespace ControlR.WebRtc.DataChannels;

// RFC 8832 section 8.2.1 assigns the DCEP message types and reserves every other value.
internal enum DcepMessageType : byte
{
  DataChannelAck = 0x02,
  DataChannelOpen = 0x03,
}
