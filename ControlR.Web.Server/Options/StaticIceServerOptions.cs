namespace ControlR.Web.Server.Options;

/// <summary>
/// One statically configured ICE server, handed to clients as given.
/// </summary>
public class StaticIceServerOptions
{
  /// <summary>
  /// Credential password, if the URLs are a TURN realm.
  /// </summary>
  public string? Credential { get; init; }

  /// <summary>
  /// The turn:, turns:, or stun: URLs of the server.
  /// </summary>
  public List<string> Urls { get; init; } = [];

  /// <summary>
  /// Credential username, if the URLs are a TURN realm.
  /// </summary>
  public string? Username { get; init; }
}
