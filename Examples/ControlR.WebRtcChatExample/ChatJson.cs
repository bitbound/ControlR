using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControlR.WebRtcChatExample;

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
