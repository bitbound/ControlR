namespace ControlR.WebRtc.Signaling;

public sealed record SdpMessage(string SessionId, RTCSessionDescription Description);
