namespace ControlR.WebRtc.Signaling;

public enum RTCSdpType
{
    Offer,
    PrAnswer,
    Answer,
    Rollback,
}

public sealed record RTCSessionDescription(RTCSdpType Type, string Sdp);

public sealed record RTCIceCandidate(
    string Candidate,
    string? SdpMid = null,
    int? SdpMLineIndex = null,
    string? UsernameFragment = null);

public sealed record SdpMessage(string SessionId, RTCSessionDescription Description);

public sealed record IceCandidateMessage(string SessionId, RTCIceCandidate Candidate);
