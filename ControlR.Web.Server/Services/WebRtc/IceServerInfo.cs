namespace ControlR.Web.Server.Services.WebRtc;

/// <summary>
/// One ICE server in the shape the WebRTC configuration dictionary takes: URLs, plus the
/// credential pair when the URLs name a TURN realm.
/// </summary>
public sealed record IceServerInfo(IReadOnlyList<string> Urls, string? Username = null, string? Credential = null)
{
  // The credential stays out of the representation, so logging a server cannot leak it.
  public override string ToString() => $"IceServerInfo {{ Urls = [{string.Join(", ", Urls)}], Username = {Username}, Credential = {(Credential is null ? "null" : "redacted")} }}";
}
