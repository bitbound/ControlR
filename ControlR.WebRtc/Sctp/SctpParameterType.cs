namespace ControlR.WebRtc.Sctp;

// The parameter types this stack sends or reads. RFC 9260 section 3.2.1 keeps parameter type
// numbers unique across all chunks, and RFC 3758 section 3.1 adds the forward TSN support.
internal enum SctpParameterType : ushort
{
  HeartbeatInfo = 1,
  StateCookie = 7,
  UnrecognizedParameter = 8,
  ForwardTsnSupported = 49152,
}
