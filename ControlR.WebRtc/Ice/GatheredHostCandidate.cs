namespace ControlR.WebRtc.Ice;

// A host candidate together with the socket that backs it. The owner of the gathered list owns
// the transport lifetime.
public sealed record GatheredHostCandidate(IceUdpTransport Transport, IceCandidate Candidate);
