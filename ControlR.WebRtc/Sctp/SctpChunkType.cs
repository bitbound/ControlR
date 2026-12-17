namespace ControlR.WebRtc.Sctp;

// RFC 9260 section 3.2 assigns these chunk type values. The numbers are not contiguous, because
// the two explicit congestion notification values are reserved and never assigned a chunk.
internal enum SctpChunkType : byte
{
  Data = 0,
  Init = 1,
  InitAcknowledgement = 2,
  SelectiveAcknowledgement = 3,
  Heartbeat = 4,
  HeartbeatAcknowledgement = 5,
  Abort = 6,
  Shutdown = 7,
  ShutdownAcknowledgement = 8,
  OperationError = 9,
  CookieEcho = 10,
  CookieAcknowledgement = 11,
  ShutdownComplete = 14,
}
