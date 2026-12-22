namespace ControlR.WebRtc.Signaling;

public sealed record RTCIceCandidate(
    string Candidate,
    string? SdpMid = null,
    int? SdpMLineIndex = null,
    string? UsernameFragment = null);
