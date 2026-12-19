namespace ControlR.WebRtc.PeerConnection;

// A W3C RTCIceServer entry: one or more URLs that share the username and credential. `turn:` and
// `stun:` URLs are dialed; `turns:`, `stuns:`, and any `transport=tcp` are skipped, and the
// `RTCPeerConnection` remarks carry the reason.
public sealed record RTCIceServer(
    IReadOnlyList<string> Urls,
    string? Username = null,
    string? Credential = null);
