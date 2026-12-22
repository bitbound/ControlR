namespace ControlR.WebRtc.Sctp;

// The error cause codes of RFC 9260 section 3.3.10.
internal enum SctpErrorCauseCode : ushort
{
  InvalidStreamIdentifier = 1,
  MissingMandatoryParameter = 2,
  StaleCookie = 3,
  OutOfResource = 4,
  UnresolvableAddress = 5,
  UnrecognizedChunkType = 6,
  InvalidMandatoryParameter = 7,
  UnrecognizedParameters = 8,
  NoUserData = 9,
  CookieReceivedWhileShuttingDown = 10,
  RestartOfAnAssociationWithNewAddresses = 11,
  UserInitiatedAbort = 12,
  ProtocolViolation = 13,
}
