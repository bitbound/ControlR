using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Signaling;

public sealed record RTCSessionDescription(RTCSdpType Type, string Sdp);
