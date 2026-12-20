namespace ControlR.WebRtcChatExample;

// A peer as the user sees it: the chat channel state decides whether messages can flow.
public sealed record ChatPeerInfo(string PeerId, string Name, bool IsOpen);
