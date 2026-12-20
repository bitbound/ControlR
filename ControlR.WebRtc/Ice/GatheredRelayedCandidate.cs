using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Ice;

// A relayed candidate together with the allocation that carries it. The owner of the gathered
// candidate owns the allocation's lifetime.
public sealed record GatheredRelayedCandidate(TurnAllocation Transport, IceCandidate Candidate);
