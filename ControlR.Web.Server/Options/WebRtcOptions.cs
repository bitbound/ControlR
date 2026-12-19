using ControlR.WebRtc.Turn;

namespace ControlR.Web.Server.Options;

/// <summary>
/// Configuration for the WebRTC data-channel transport: where clients find their ICE servers and
/// the shared secret used to mint time-limited TURN credentials for the self-hosted server.
/// </summary>
public class WebRtcOptions
{
  /// <summary>
  /// Section name in appsettings.json.
  /// </summary>
  public const string SectionKey = "WebRtc";

  /// <summary>
  /// The shortest lifetime the startup guard accepts for a configured mint. The mint's protocol
  /// floor is 1 s, but a credential that short expires before a client on a real network finishes
  /// ICE gathering and the Allocate round trip.
  /// </summary>
  public static readonly TimeSpan MinConfiguredCredentialLifetime = TimeSpan.FromMinutes(1);

  /// <summary>
  /// Bearer token of the Cloudflare TURN key from the Cloudflare Realtime dashboard. Together with
  /// <see cref="CloudflareTurnKeyId"/> it makes Cloudflare the first provider tried.
  /// </summary>
  public string? CloudflareTurnApiToken { get; init; }

  /// <summary>
  /// Identifier of the Cloudflare TURN key the credentials are generated under.
  /// </summary>
  public string? CloudflareTurnKeyId { get; init; }

  /// <summary>
  /// How long Cloudflare credentials last, clamped to the range Cloudflare accepts.
  /// </summary>
  public TimeSpan CloudflareTurnTtl { get; init; } = TimeSpan.FromHours(24);

  /// <summary>
  /// ICE servers handed to clients verbatim when no credential provider applies.
  /// </summary>
  public List<StaticIceServerOptions> IceServers { get; init; } = [];

  /// <summary>
  /// Lifetime of a minted shared-secret credential. With <see cref="TurnSecret"/> set, values
  /// outside <see cref="MinConfiguredCredentialLifetime"/> to
  /// <see cref="TurnLongTermCredentials.MaxLifetime"/> fail startup.
  /// </summary>
  public TimeSpan TurnCredentialLifetime { get; init; } = TimeSpan.FromMinutes(30);

  /// <summary>
  /// Host of the self-hosted TURN server. When unset, the host of the configured public base URL is used.
  /// </summary>
  public string? TurnHost { get; init; }

  /// <summary>
  /// Port of the self-hosted TURN server.
  /// </summary>
  public int TurnPort { get; init; } = 3478;

  /// <summary>
  /// Shared secret of the self-hosted TURN server: the Eturnal secret or the coTURN static auth
  /// secret. Setting it enables minting time-limited credentials.
  /// </summary>
  public string? TurnSecret { get; init; }

  /// <summary>
  /// Username part of a minted credential. The mint prefixes it with the expiry.
  /// </summary>
  public string TurnUsername { get; init; } = "controlr";
}
