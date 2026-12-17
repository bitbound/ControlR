namespace ControlR.WebRtc.Sctp;

// The parameter types this stack sends or reads. RFC 9260 section 3.2.1 keeps parameter type
// numbers unique across all chunks.
internal enum SctpParameterType : ushort
{
  HeartbeatInfo = 1,
  StateCookie = 7,
  UnrecognizedParameter = 8,
}
