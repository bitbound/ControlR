
namespace ControlR.Web.Server.Services.Assist;

/// <summary>
/// One technician inside a session. Several belong to a session at once, and each carries what is
/// per-peer rather than per-session: the relay access token, the consent nonce, and the status that
/// ages the consent prompt.
/// The <c>ViewerId</c> identifies this peer to the customer's app and to the relay. The relay pairs a
/// responder with a requester on an opaque <c>Guid</c> plus a role and knows nothing about assist, so
/// that id is what the pair is keyed by, and two viewers never share one. That is what keeps one
/// viewer's relay credentials from opening another viewer's stream. <c>AccessToken</c> is minted per
/// viewer at consent rather than per session at creation, so a peer the customer never approves never
/// holds usable relay credentials. Treat it as secret.
/// </summary>
public sealed record AssistViewer(
  Guid ViewerId,
  string ConnectionId,
  string UserId,
  string DisplayName,
  string? Email,
  string AccessToken,
  AssistViewerStatus Status,
  DateTimeOffset CreatedAt,
  DateTimeOffset StatusChangedAt,
  Guid? ConsentNonce);
