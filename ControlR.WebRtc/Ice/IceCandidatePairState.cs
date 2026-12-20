namespace ControlR.WebRtc.Ice;

// The candidate pair states of RFC 8445 section 6.1.2.6.
public enum IceCandidatePairState
{
  Frozen,
  Waiting,
  InProgress,
  Succeeded,
  Failed,
}
