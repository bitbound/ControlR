namespace ControlR.Web.Server.Authn;

/// <summary>
/// Decides whether the OIDC options are usable and normalizes the operator-supplied values.
/// Startup validation and runtime status read the same rules, so they live outside the registration.
/// </summary>
internal static class OidcConfigurationRules
{
  internal static bool IsConfigured(OidcOptions oidcOptions) =>
    !string.IsNullOrWhiteSpace(oidcOptions.Authority) &&
    !string.IsNullOrWhiteSpace(oidcOptions.ClientId) &&
    !string.IsNullOrWhiteSpace(oidcOptions.ClientSecret) &&
    IsAuthorityValid(oidcOptions) &&
    ResolveScopes(oidcOptions).Contains("openid", StringComparer.OrdinalIgnoreCase);

  internal static string ResolveGroupsClaim(OidcOptions oidcOptions) =>
    string.IsNullOrWhiteSpace(oidcOptions.GroupsClaim)
      ? OidcOptions.DefaultGroupsClaim
      : oidcOptions.GroupsClaim.Trim();

  // The scopes are taken from config as-is, so blank entries are filtered and survivors trimmed.
  // An operator who lists only blank entries gets the documented default list, not an empty scope set.
  internal static string[] ResolveScopes(OidcOptions oidcOptions)
  {
    var scopes = new List<string>();
    foreach (var scope in oidcOptions.Scopes)
    {
      var trimmed = scope?.Trim();
      if (!string.IsNullOrWhiteSpace(trimmed))
      {
        scopes.Add(trimmed);
      }
    }
    return scopes.Count == 0 ? [.. OidcOptions.DefaultScopes] : scopes.ToArray();
  }

  // The handler builds the metadata address from the raw option string, while Uri.TryCreate trims
  // whitespace and reports an empty Query or Fragment for a bare delimiter, so the raw value is
  // checked before parsing.
  private static bool IsAuthorityValid(OidcOptions oidcOptions) =>
    oidcOptions.Authority is { } authority &&
    !authority.Any(char.IsWhiteSpace) &&
    !authority.EndsWith('?') &&
    !authority.EndsWith('#') &&
    Uri.TryCreate(authority, UriKind.Absolute, out var uri) &&
    !string.IsNullOrEmpty(uri.Host) &&
    uri.Query.Length == 0 &&
    uri.Fragment.Length == 0 &&
    (uri.Scheme == Uri.UriSchemeHttps ||
      (!oidcOptions.RequireHttpsMetadata && uri.Scheme == Uri.UriSchemeHttp));
}