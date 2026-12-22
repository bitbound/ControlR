using System.Text.Json;

namespace ControlR.WebRtcChatExample;

// One envelope carries the whole signaling dialect. `type` selects the meaning and each type
// fills the members it needs. The server stamps `from` itself so a client cannot spoof one.
public sealed record ChatEnvelope
{
  public string? From { get; init; }
  public string? Kind { get; init; }
  public string? Name { get; init; }
  public JsonElement? Payload { get; init; }
  public string? PeerId { get; init; }
  public IReadOnlyList<PeerInfo>? Peers { get; init; }
  public string? Room { get; init; }
  public string? To { get; init; }
  public required string Type { get; init; }
}
