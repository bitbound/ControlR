namespace ControlR.WebRtc.DataChannels;

// The SCTP payload protocol identifiers of the WebRTC data channel profile. RFC 8832 section 8.1
// assigns 50 to DCEP, and RFC 8831 section 8 assigns the rest. The two empty identifiers exist
// because RFC 8831 section 6.6 sends one zero byte in place of an empty message.
internal static class WebRtcPayloadProtocolIdentifier
{
  public const uint Binary = 53;
  public const uint BinaryEmpty = 57;
  public const uint Dcep = 50;
  public const uint String = 51;
  public const uint StringEmpty = 56;
}
