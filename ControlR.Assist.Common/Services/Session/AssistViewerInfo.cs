
namespace ControlR.Assist.Services.Session;

/// <summary>
/// A viewer this app is currently serving, for the list the customer manages.
/// </summary>
/// <param name="ViewerId">The id the server issued for this join, which also keys the relay pair.</param>
/// <param name="DisplayName">What the viewer's account carries as a name, which may be missing.</param>
/// <param name="Email">The viewer's email, which the server falls back to for display.</param>
/// <param name="IsViewOnly">Whether the customer has this viewer pinned to watching only.</param>
public sealed record AssistViewerInfo(
  Guid ViewerId,
  string? DisplayName,
  string? Email,
  bool IsViewOnly);
