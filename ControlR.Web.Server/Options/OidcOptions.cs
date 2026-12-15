using ControlR.Libraries.DataRedaction;

namespace ControlR.Web.Server.Options;

/// <summary>
/// Configuration for single sign-on through an OpenID Connect authority. The whole provider reads nothing
/// until <see cref="Authority"/>, <see cref="ClientId"/> and <see cref="ClientSecret"/> are all set, so an
/// instance that leaves them alone has no single sign-on and behaves exactly as it did without this section.
/// </summary>
public class OidcOptions
{
  /// <summary>
  /// The default membership claim the admission gate reads.
  /// </summary>
  public const string DefaultGroupsClaim = "groups";

  /// <summary>
  /// The configuration section key for OidcOptions in appsettings.json.
  /// </summary>
  public const string SectionKey = "Oidc";

  /// <summary>
  /// The default OAuth scopes the server requests from the authority.
  /// </summary>
  public static readonly string[] DefaultScopes = ["openid", "profile", "email"];

  /// <summary>
  /// The authority to sign in against, such as https://keycloak.example.com/realms/controlr.
  /// Its well-known configuration must be reachable by the server. Set together with
  /// <see cref="ClientId"/> and <see cref="ClientSecret"/> to enable single sign-on.
  /// A first sign-in from an account the server has never seen creates that account, joining the
  /// existing tenant or creating the first one. This is independent of
  /// <c>AppOptions:EnablePublicRegistration</c>, which cannot be enabled alongside single sign-on.
  /// </summary>
  public string? Authority { get; init; }

  /// <summary>
  /// The client ID registered for this server at the authority.
  /// </summary>
  public string? ClientId { get; init; }

  /// <summary>
  /// The client secret registered for this server at the authority.
  /// This value is protected and should be stored securely.
  /// </summary>
  [ProtectedDataClassification]
  public string? ClientSecret { get; init; }

  /// <summary>
  /// The label the login page shows for the provider.
  /// </summary>
  public string? DisplayName { get; init; } = "Single Sign-On";

  /// <summary>
  /// Ends the identity-provider session on sign-out through its end-session endpoint. Turn this off
  /// only for an authority that cannot support OIDC RP-Initiated Logout.
  /// </summary>
  public bool EnableRpInitiatedLogout { get; init; } = true;

  /// <summary>
  /// Names the claim that carries the identity's group or role membership at the authority.
  /// Defaults to <c>groups</c>. Set this to whatever the authority actually emits, such as
  /// <c>roles</c> or <c>appRoles</c>, instead of reconfiguring the authority to rename its claim.
  /// The value is used as the JSON key when the userinfo document is mapped, so the mapping is exact.
  /// The admission check compares claim types case-insensitively, so the authority's spelling
  /// only matters at the mapping step. Only a top-level claim is read, so an authority that nests
  /// membership, such as Keycloak's <c>realm_access.roles</c>, needs a provider-side mapper that
  /// emits a flat claim of this name.
  /// </summary>
  public string GroupsClaim { get; init; } = DefaultGroupsClaim;

  /// <summary>
  /// Restricts sign-in to identities whose claim named by <see cref="GroupsClaim"/> contains at least one
  /// of these values. The matching groups are configured at the identity provider, and the values here must
  /// match what the authority emits. An empty list admits every identity the authority authenticates. The
  /// restriction covers sign-in, first-time registration and account linking, and a refused identity creates
  /// no account. Clear the list and restart to admit everyone again.
  /// An authority that reports group overage instead of listing the groups refuses the sign-in and says so.
  /// The server does not request the membership scope on your behalf: authorities that release the
  /// membership claim only when a scope asks for it need that scope listed in <see cref="Scopes"/>.
  /// </summary>
  public string[] RequiredGroups { get; init; } = [];

  /// <summary>
  /// Whether the authority's metadata endpoint must use HTTPS. Defaults to true.
  /// Set to false only for a LAN-only authority served over plain HTTP.
  /// </summary>
  public bool RequireHttpsMetadata { get; init; } = true;

  /// <summary>
  /// The OAuth scopes the server requests from the authority. Defaults to
  /// <c>openid profile email</c>. The default keeps email because an authority that omits it
  /// leaves the sign-up form blank. Authorities that release the membership claim only when a
  /// scope asks for it need that scope listed here; Entra ID releases groups from the app
  /// registration's optional-claim setting and needs no scope beyond <c>openid</c>.
  /// </summary>
  public string[] Scopes { get; init; } = [.. DefaultScopes];
}
