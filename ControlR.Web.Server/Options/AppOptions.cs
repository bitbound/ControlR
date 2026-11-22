using ControlR.Libraries.DataRedaction;

namespace ControlR.Web.Server.Options;

/// <summary>
/// Application configuration options for ControlR web server.
/// </summary>
public class AppOptions
{
  /// <summary>
  /// The default membership claim the admission gate reads.
  /// </summary>
  public const string DefaultGroupsClaim = "groups";

  /// <summary>
  /// The configuration section key for AppOptions in appsettings.json.
  /// </summary>
  public const string SectionKey = "AppOptions";

  /// <summary>
  /// The default OAuth scopes the server requests from the OIDC authority.
  /// </summary>
  public static readonly string[] DefaultOidcScopes = ["openid", "profile", "email"];

  /// <summary>
  /// The maximum allowed time difference between the agent's signed timestamp and the server's
  /// current time. If the difference exceeds this value, the agent's connection request is rejected.
  /// </summary>
  /// <remarks>
  /// <para>
  /// A value of <c>null</c> disables timestamp verification entirely. This allows agents with
  /// unbounded clock drift to connect, but also opens the door to replay attacks — signed
  /// connection requests can be captured and reused indefinitely.
  /// </para>
  /// <para>
  /// For most deployments, a tolerance of 30-60 seconds is recommended to balance between
  /// allowing for legitimate clock skew and limiting the window for replay attacks.
  /// </para>
  /// </remarks>
  public TimeSpan? AgentClockSkewTolerance { get; init; }

  /// <summary>
  /// The number of days to retain installer key usage history.
  /// Usage entries older than this are excluded from installer key history queries and cleaned up by a background service.
  /// Values less than or equal to 0 disable history expiration and retain usage history indefinitely.
  /// </summary>
  public int AgentInstallerKeyHistoryDays { get; init; } = 90;

  /// <summary>
  /// The name that appears in TOTP authenticator apps when users set up two-factor authentication.
  /// </summary>
  public string? AuthenticatorIssuerName { get; init; }

  /// <summary>
  /// The number of days to retain authorization change log entries.
  /// Entries older than this are pruned by a background service.
  /// Set to 0 or less to disable pruning and retain entries indefinitely.
  /// </summary>
  public int AuthorizationChangeLogRetentionDays { get; init; } = 365;

  /// <summary>
  /// Array of allowed origins for CORS.
  /// Only used when EnableCors is true.
  /// </summary>
  public string[] CorsAllowedOrigins { get; init; } = [];

  /// <summary>
  /// The default theme mode for unauthenticated users.
  /// Authenticated users have their own per-user theme preference.
  /// </summary>
  public ThemeMode DefaultThemeMode { get; init; }

  /// <summary>
  /// When enabled, the Desktop Preview button is hidden on the Remote Control page
  /// and the desktop preview endpoint refuses to serve requests.
  /// Use this to disable the feature entirely on servers where it isn't appropriate.
  /// </summary>
  public bool DisableDesktopPreview { get; init; }

  /// <summary>
  /// Disables all email sending from the application.
  /// When enabled, no emails will be sent for account confirmation, password reset, etc.
  /// </summary>
  public bool DisableEmailSending { get; init; }

  /// <summary>
  /// Disables the one-time first-user self-registration bootstrap.
  /// By default, public registration is available only while the server has zero users;
  /// it is automatically disabled once the first user is created. The first user created
  /// through this flow is promoted to server administrator and first-tenant admin.
  /// Set this to <c>true</c> to disable the bootstrap entirely. Existing installations
  /// without this key set retain the prior behavior (self-registration enabled).
  /// Independent of <see cref="EnablePublicRegistration"/>, which controls ongoing open signup.
  /// </summary>
  public bool DisableFirstUserSelfRegistration { get; init; }

  /// <summary>
  /// Refuses local passwords, passkeys and local registration, leaving the configured external
  /// providers as the only interactive sign-in methods. Personal access tokens, logon tokens, service
  /// accounts and agent signatures are unaffected, and recovery from an unreachable provider is to
  /// set this back to <c>false</c> and restart.
  /// </summary>
  public bool DisableLocalAuth { get; init; }

  /// <summary>
  /// When enabled, only the device access pages remain visible. All other UI routes, including
  /// the Identity account pages, render a not-found view. API endpoints are unaffected.
  /// Use this on instances where an external application manages the server through the API.
  /// </summary>
  public bool DisableMainUi { get; init; }

  /// <summary>
  /// The Gateway IP address that must match the IP address used by the Docker gateway.
  /// This is used for proper network configuration in Docker environments.
  /// </summary>
  public string? DockerGatewayIp { get; init; }

  /// <summary>
  /// Automatically obtains Cloudflare IPs from https://www.cloudflare.com/ips-v4
  /// and adds them to the KnownNetworks list for forwarded headers.
  /// </summary>
  public bool EnableCloudflareProxySupport { get; init; }

  /// <summary>
  /// When enabled, CORS middleware will be applied and origins specified
  /// in CorsAllowedOrigins will be permitted. If disabled, CORS is not applied.
  /// </summary>
  public bool EnableCors { get; init; }

  /// <summary>
  /// Enables detailed error messages from Entity Framework Core when database errors occur.
  /// This can be helpful for debugging but may leak sensitive information, so it is disabled by default.
  /// Enabling this incurs a small performance cost.
  /// </summary>
  public bool EnableDatabaseDetailedErrors { get; init; }

  /// <summary>
  /// Whether to enable the configuration provider for Docker Secrets.
  /// When enabled, the application will read secrets from Docker's secret management system.
  /// </summary>
  public bool EnableDockerSecrets { get; init; }

  /// <summary>
  /// Enables the interactive bearer-token login flow exposed through ASP.NET Core Identity API endpoints.
  /// </summary>
  public bool EnableInteractiveBearerLogin { get; init; }

  /// <summary>
  /// When enabled, bypasses KnownProxies/KnownIpNetworks checks and trusts all forwarded headers
  /// from the reverse proxy. Only enable this in secure environments where the reverse proxy
  /// is guaranteed to be the only source of incoming traffic.
  /// </summary>
  public bool EnableNetworkTrust { get; init; }

  /// <summary>
  /// Whether to make self-registration permanently publicly available.
  /// When enabled, anyone can create an account without an invitation, regardless of how
  /// many users already exist. Use this for public demo or evaluation deployments.
  /// Independent of <see cref="DisableFirstUserSelfRegistration"/>, which disables the one-time
  /// bootstrap that auto-disables after the first user is created.
  /// </summary>
  public bool EnablePublicRegistration { get; init; }

  /// <summary>
  /// When enabled, the Scalar UI endpoint for exploring the OpenAPI document is served.
  /// Recommended for development/debugging; disable in production.
  /// </summary>
  public bool EnableScalarUi { get; init; }

  /// <summary>
  /// If enabled, detailed errors will be sent to the SignalR client when exceptions occur
  /// during hub method invocations. This can be helpful for debugging but may leak sensitive
  /// information, so it is disabled by default.
  /// </summary>
  public bool EnableSignalrDetailedErrors { get; init; }

  /// <summary>
  /// Number of days after which external user accounts with no recent login activity are cleaned up.
  /// External accounts whose <see cref="AppUser.LastLogin"/> is older than this
  /// threshold are removed by a background service. Accounts that have never logged in are not removed.
  /// Set to 0 or less to disable external user cleanup.
  /// </summary>
  public int ExternalUserCleanupAfterDays { get; init; } = 30;

  /// <summary>
  /// The client ID for GitHub OAuth authentication.
  /// Create an OAuth app in GitHub and set this value to enable GitHub login.
  /// </summary>
  public string? GitHubClientId { get; init; }

  /// <summary>
  /// The client secret for GitHub OAuth authentication.
  /// This value is protected and should be stored securely.
  /// </summary>
  [ProtectedDataClassification]
  public string? GitHubClientSecret { get; init; }

  /// <summary>
  /// The name of the in-memory database to use when UseInMemoryDatabase is enabled.
  /// Primarily used for testing and development environments.
  /// </summary>
  public string? InMemoryDatabaseName { get; init; }

  /// <summary>
  /// Lifetime of interactive bearer access tokens issued by ASP.NET Core Identity.
  /// </summary>
  public int InteractiveBearerTokenExpirationMinutes { get; init; } = 60;

  /// <summary>
  /// Lifetime of refresh tokens issued by ASP.NET Core Identity for interactive bearer logins.
  /// </summary>
  public int InteractiveRefreshTokenExpirationDays { get; init; } = 30;

  /// <summary>
  /// Array of known network CIDR ranges that are trusted for forwarded headers.
  /// Used by the ForwardedHeadersMiddleware to validate proxy requests.
  /// </summary>
  public string[] KnownNetworks { get; init; } = [];

  /// <summary>
  /// Array of known proxy IP addresses that are trusted for forwarded headers.
  /// Used by the ForwardedHeadersMiddleware to validate proxy requests.
  /// </summary>
  public string[] KnownProxies { get; init; } = [];

  /// <summary>
  /// Number of days after which orphaned logon-token permission grant rows are cleaned up.
  /// Grant rows outlive their tokens (deleted on consumption) because the cookie session
  /// keeps using them; the cutoff must exceed the maximum token lifetime plus the longest
  /// possible session lifetime. Rows older than this threshold are removed by a background
  /// service. Set to 0 or less to disable grant cleanup.
  /// </summary>
  public int LogonTokenGrantCleanupAfterDays { get; init; } = 21;

  /// <summary>
  /// The maximum allowed file size for transfers in the remote File System component.
  /// Set to 0 or less for no limit. Default is 100 MB (104857600 bytes).
  /// </summary>
  public long MaxFileTransferSize { get; init; } = 100 * 1024 * 1024;// 100 MB default

  /// <summary>
  /// The client ID for Microsoft account authentication.
  /// Create an App Registration in Azure and set this value to enable Microsoft login.
  /// </summary>
  public string? MicrosoftClientId { get; init; }

  /// <summary>
  /// The client secret for Microsoft account authentication.
  /// This value is protected and should be stored securely.
  /// </summary>
  [ProtectedDataClassification]
  public string? MicrosoftClientSecret { get; init; }

  /// <summary>
  /// The OIDC authority to sign in against, such as https://keycloak.example.com/realms/controlr.
  /// Its well-known configuration must be reachable by the server. Set together with
  /// <see cref="OidcClientId"/> and <see cref="OidcClientSecret"/> to enable single sign-on.
  /// A first sign-in from an account the server has never seen is a registration, and is refused
  /// while <see cref="EnablePublicRegistration"/> is off. The exception is first-user bootstrap,
  /// which allows registration while the instance has no users and
  /// <see cref="DisableFirstUserSelfRegistration"/> is off.
  /// </summary>
  public string? OidcAuthority { get; init; }

  /// <summary>
  /// The client ID registered for this server at the OIDC authority.
  /// </summary>
  public string? OidcClientId { get; init; }

  /// <summary>
  /// The client secret registered for this server at the OIDC authority.
  /// This value is protected and should be stored securely.
  /// </summary>
  [ProtectedDataClassification]
  public string? OidcClientSecret { get; init; }

  /// <summary>
  /// The label the login page shows for the OIDC provider.
  /// </summary>
  public string? OidcDisplayName { get; init; } = "Single Sign-On";

  /// <summary>
  /// Names the claim that carries the identity's group or role membership at the OIDC authority.
  /// Defaults to <c>groups</c>. Set this to whatever the authority actually emits, such as
  /// <c>roles</c> or <c>appRoles</c>, instead of reconfiguring the authority to rename its claim.
  /// The value is used as the JSON key when the userinfo document is mapped, so the mapping is exact.
  /// The admission check compares claim types case-insensitively, so the authority's spelling
  /// only matters at the mapping step. Only a top-level claim is read, so an authority that nests
  /// membership, such as Keycloak's <c>realm_access.roles</c>, needs a provider-side mapper that
  /// emits a flat claim of this name.
  /// </summary>
  public string OidcGroupsClaim { get; init; } = DefaultGroupsClaim;

  /// <summary>
  /// Restricts OIDC sign-in to identities whose claim named by <see cref="OidcGroupsClaim"/> contains
  /// at least one of these values. The matching groups are configured at the identity provider, and the
  /// values here must match what the authority emits. An empty list admits every identity the authority
  /// authenticates. The restriction covers sign-in, first-time registration and account linking, and a
  /// refused identity creates no account. Clear the list and restart to admit everyone again.
  /// An authority that reports group overage instead of listing the groups refuses the sign-in and says so.
  /// The server does not request the membership scope on your behalf: authorities that release the
  /// membership claim only when a scope asks for it need that scope listed in <see cref="OidcScopes"/>.
  /// </summary>
  public string[] OidcRequiredGroups { get; init; } = [];

  /// <summary>
  /// Whether the OIDC authority's metadata endpoint must use HTTPS. Defaults to true.
  /// Set to false only for a LAN-only authority served over plain HTTP.
  /// </summary>
  public bool OidcRequireHttpsMetadata { get; init; } = true;

  /// <summary>
  /// The OAuth scopes the server requests from the OIDC authority. Defaults to
  /// <c>openid profile email</c>. The default keeps email because an authority that omits it
  /// leaves the sign-up form blank. Authorities that release the membership claim only when a
  /// scope asks for it need that scope listed here; Entra ID releases groups from the app
  /// registration's optional-claim setting and needs no scope beyond <c>openid</c>.
  /// </summary>
  public string[] OidcScopes { get; init; } = [.. DefaultOidcScopes];

  /// <summary>
  /// If enabled, signing in with a passkey will effectively add the "remember me" option.
  /// This provides a more seamless authentication experience for passkey users.
  /// </summary>
  public bool PersistPasskeyLogin { get; init; }

  /// <summary>
  /// The public URL of this server, e.g. "https://controlr.example.com".
  /// </summary>
  /// <remarks>
  /// Used to build links that leave this server and to address the device half of a relay session.
  /// Include the scheme and, if non-standard, the port. A trailing slash is optional. Do not include
  /// a path, query, or fragment. This is the only origin used for emailed links, and it must also be
  /// reachable from the devices that relay sessions target. Without it, those links cannot be built
  /// and relay sessions fall back to the viewing browser's own address.
  /// </remarks>
  public string? PublicBaseUrl { get; init; }

  /// <summary>
  /// Whether users must confirm their email address before being allowed to log in.
  /// If true, you must also configure SMTP settings below.
  /// </summary>
  public bool RequireUserEmailConfirmation { get; init; }

  /// <summary>
  /// Whether each user must have a unique email address.
  /// When set to false, multiple accounts can share the same email, or they can have no email at all.
  /// Defaults to true in production, false in development.
  /// </summary>
  public bool RequireUserUniqueEmail { get; init; } = true;

  /// <summary>
  /// Maximum failed service-account authentication attempts allowed per limiter window.
  /// Set to 0 or less to disable the pre-authentication limiter for x-api-key requests.
  /// </summary>
  public int ServiceAccountAuthFailureLimit { get; init; } = 5;

  /// <summary>
  /// Size of the fixed window used by the service-account authentication rate limiter.
  /// Set to 0 or less to disable the pre-authentication limiter for x-api-key requests.
  /// </summary>
  public int ServiceAccountAuthFailureWindowMinutes { get; init; } = 5;

  /// <summary>
  /// Number of days after which service account credentials that were revoked or expired are
  /// permanently deleted from the database by a background service. Applies to both
  /// server-scoped and tenant-scoped credentials. Set to 0 or less to disable automatic deletion.
  /// Credentials can also be deleted manually from the service accounts pages at any time.
  /// </summary>
  public int ServiceAccountCredentialCleanupAfterDays { get; init; } = 30;

  /// <summary>
  /// Whether to check certificate revocation for SMTP connections.
  /// Enabled by default for security.
  /// </summary>
  public bool SmtpCheckCertificateRevocation { get; init; } = true;

  /// <summary>
  /// The display name used in outgoing emails from the application.
  /// Used for account confirmation and password reset emails.
  /// </summary>
  public string? SmtpDisplayName { get; init; }

  /// <summary>
  /// The email address used as the sender for outgoing emails.
  /// Used for account confirmation and password reset emails.
  /// </summary>
  public string? SmtpEmail { get; init; }

  /// <summary>
  /// The SMTP server hostname or IP address for sending emails.
  /// Used for account confirmation and password reset emails.
  /// </summary>
  public string? SmtpHost { get; init; }

  /// <summary>
  /// The local domain for SMTP connections.
  /// Optional setting for SMTP configuration.
  /// </summary>
  public string? SmtpLocalDomain { get; init; }

  /// <summary>
  /// The password for SMTP authentication.
  /// This value is protected and should be stored securely.
  /// </summary>
  [ProtectedDataClassification]
  public string? SmtpPassword { get; init; }

  /// <summary>
  /// The port number for SMTP connections.
  /// Default is 587 (submission port).
  /// </summary>
  public int SmtpPort { get; init; } = 587;

  /// <summary>
  /// The username for SMTP authentication.
  /// Used when the SMTP server requires authentication.
  /// </summary>
  public string? SmtpUserName { get; init; }

  /// <summary>
  /// When enabled, extra logs will be written for all HTTP requests and responses.
  /// This is useful for debugging but should be disabled in production for performance.
  /// See https://learn.microsoft.com/en-us/aspnet/core/fundamentals/http-logging for details.
  /// </summary>
  public bool UseHttpLogging { get; init; }

  /// <summary>
  /// When enabled, uses an in-memory database instead of PostgreSQL.
  /// Primarily used for testing and development environments.
  /// </summary>
  public bool UseInMemoryDatabase { get; init; }
}