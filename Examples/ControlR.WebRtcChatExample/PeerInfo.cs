namespace ControlR.WebRtcChatExample;

// A roster entry as the server hands it out.
public sealed record PeerInfo(string PeerId, string Name);
