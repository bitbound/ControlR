namespace ControlR.WebRtc.PeerConnection;

// A W3C RTCIceServer entry: one or more URLs that share the username and credential. Only `turn:`
// and `stun:` URLs on the UDP transport are dialed; `turns:`, `stuns:`, and any `transport=tcp`
// are skipped with no signal, because the TURN client speaks UDP only.
public sealed record RTCIceServer(
    IReadOnlyList<string> Urls,
    string? Username = null,
    string? Credential = null);
