namespace ControlR.WebRtc.Signaling;

public sealed record IceCandidateMessage(string SessionId, RTCIceCandidate Candidate);
