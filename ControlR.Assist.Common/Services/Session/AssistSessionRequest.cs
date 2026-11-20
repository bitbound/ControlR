
namespace ControlR.Assist.Services.Session;

/// <summary>
/// Everything one responder host needs to open its half of a viewer's relay pair.
/// </summary>
public sealed record AssistSessionRequest(
  Uri ServerUri,
  // The key this peer's relay pair is opened on. The relay pairs a responder with a requester on an
  // opaque Guid plus a role, so each viewer needs its own, and the browser side of the same viewer
  // opens the identical id. The assist session id stays on the hub control plane.
  Guid ViewerId,
  string AccessToken,
  string? ViewerDisplayName);
