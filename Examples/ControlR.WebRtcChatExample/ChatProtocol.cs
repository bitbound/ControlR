using System.Text.Json;
using System.Text.Json.Serialization;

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

// A peer as the user sees it: the chat channel state decides whether messages can flow.
public sealed record ChatPeerInfo(string PeerId, string Name, bool IsOpen);

// A roster entry as the server hands it out.
public sealed record PeerInfo(string PeerId, string Name);

// Wire conventions shared by the desktop app, the console peer, the server, and the browser page:
// camelCase names, case-insensitive reads, omitted nulls, and SDP types written as "offer" and
// "answer". That is also the browser's own JSON shape, so one serialization drives every peer.
public static class ChatJson
{
  public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
  {
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
  };
}
