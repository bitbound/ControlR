namespace ControlR.WebRtc.Sctp;

// The association states of RFC 9260 section 4.
internal enum SctpAssociationState
{
  New,
  CookieWait,
  CookieEchoed,
  Established,
  ShutdownPending,
  ShutdownSent,
  ShutdownReceived,
  ShutdownAckSent,
  Closed,
}
