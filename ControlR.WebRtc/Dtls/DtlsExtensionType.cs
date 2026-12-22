namespace ControlR.WebRtc.Dtls;

internal enum DtlsExtensionType : ushort
{
  // RFC 4492 sections 5.1.1 and 5.1.2.
  SupportedGroups = 10,
  EcPointFormats = 11,

  // RFC 5246 section 7.4.1.4.1.
  SignatureAlgorithms = 13,

  // RFC 7627 section 1.
  ExtendedMasterSecret = 23,

  // RFC 5746 section 3.2.
  RenegotiationInfo = 0xFF01,
}
