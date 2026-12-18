namespace ControlR.WebRtc.Sctp;

// The parameter types this stack sends, reads, or ignores on purpose. RFC 9260 section 3.2.1 keeps
// parameter type numbers unique across all chunks, and RFC 3758 section 3.1 adds the forward TSN
// support. A type outside this set takes the Table 3 action of its high bits, which quotes it to the
// peer as unrecognized and can end the scan, so every type this endpoint knows by name belongs here.
internal enum SctpParameterType : ushort
{
  // RFC 9260 section 3.3.2.1.1 and section 3.3.2.1.2. One association rides one DTLS channel per
  // RFC 8261 section 6.1, so an address a peer names in its INIT carries nothing this stack uses.
  Ipv4Address = 5,
  Ipv6Address = 6,
  StateCookie = 7,
  UnrecognizedParameter = 8,
  CookiePreservative = 9,

  // RFC 9260 section 3.3.2.1.4 deprecated this parameter, but an INIT carrying it still has to be
  // answered with an ABORT, so this stack reads it.
  HostNameAddress = 11,
  SupportedAddressTypes = 12,
  ForwardTsnSupported = 49152,
}
