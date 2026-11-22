using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;

namespace ControlR.Web.Server.Startup;

/// <summary>
/// Registers a generic OpenID Connect provider so an instance can hand sign-in to an external
/// identity provider such as Entra, Okta, Authentik, or Keycloak. The configuration is instance-wide,
/// matching the GitHub and Microsoft registrations in <see cref="AuthenticationRegistrationExtensions"/>.
/// Signing in an already-linked user works regardless of the public registration setting, because
/// <c>SignInManager.ExternalLoginSignInAsync</c> runs before <c>UserCreator</c> consults it. A first
/// sign-in from an address the server has never seen is a registration and is refused while public
/// registration is off, except during first-user bootstrap when the instance has no users yet.
/// </summary>
internal static class OpenIdConnectRegistration
{
  internal const string AdmissionOverageMessage =
    "This server restricts sign-in by group membership, but the identity provider reported that this account "
    + "belongs to more groups than it can list in a token. Ask your administrator to assign a smaller set of groups.";

  internal const string AdmissionRefusedMessage =
    "This account is not a member of any group authorized to sign in to this server. Contact your administrator.";

  // Entra's code flow reports the same overage as a list of claim names, one entry per name, so the
  // configured claim appears there when the authority refuses to inline the membership list.
  internal const string ClaimNamesClaimType = "_claim_names";

  // An authority that will not inline the membership list signals that instead, so an empty claim set
  // here means the check could not be made rather than that the account is unauthorized.
  internal const string GroupOverageClaimType = "hasgroups";

  internal const string Scheme = "ControlR.Oidc";

  internal static AuthenticationBuilder AddControlrOpenIdConnect(
    this AuthenticationBuilder builder,
    AppOptions appOptions)
  {
    if (!IsConfigured(appOptions))
    {
      return builder;
    }

    return builder.AddOpenIdConnect(
      Scheme,
      appOptions.OidcDisplayName,
      options => Configure(options, appOptions));
  }

  internal static void Configure(OpenIdConnectOptions options, AppOptions appOptions)
  {
    options.Authority = appOptions.OidcAuthority;
    options.ClientId = appOptions.OidcClientId;
    options.ClientSecret = appOptions.OidcClientSecret;
    options.SignInScheme = IdentityConstants.ExternalScheme;
    options.ResponseType = "code";
    // Pinned explicitly so a future framework default change cannot silently drop the code challenge.
    options.UsePkce = true;
    options.RequireHttpsMetadata = appOptions.OidcRequireHttpsMetadata;
    options.GetClaimsFromUserInfoEndpoint = true;
    // The operator controls the scope list through OidcScopes. The server does not add a membership
    // scope on its own: an authority that releases membership only on a requested scope needs that
    // scope listed, and an authority that rejects an unknown scope must not be asked for one.
    options.Scope.Clear();
    foreach (var scope in ResolveScopes(appOptions))
    {
      options.Scope.Add(scope);
    }
    var groupsClaim = ResolveGroupsClaim(appOptions);

    // Issuer and audience validation come from the authority metadata, so only the claim-type
    // mappings are set here. Mutate this object rather than replacing it wholesale.
    options.TokenValidationParameters.NameClaimType = "name";
    options.TokenValidationParameters.RoleClaimType = "role";
    options.ClaimActions.MapJsonKey(ClaimTypes.Email, "email");
    options.ClaimActions.MapJsonKey(ClaimTypes.Name, "name");
    options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
    // The userinfo document is read only through these actions, so the configured name has to be
    // mapped explicitly or the admission check never sees it. The same holds for the overage marker.
    options.ClaimActions.MapJsonKey(groupsClaim, groupsClaim);
    options.ClaimActions.MapJsonKey(GroupOverageClaimType, GroupOverageClaimType);

    // TicketReceived is the last event before the external cookie is written, and by then the
    // principal carries both the id_token claims and the userinfo claims. Refusing here covers
    // sign-in, registration and account linking with one gate, because all three challenge this
    // same scheme, and it leaves no cookie behind for a later page to consume.
    options.Events.OnTicketReceived = context =>
    {
      if (IsAdmitted(context.Principal, appOptions))
      {
        return Task.CompletedTask;
      }

      context.HandleResponse();
      var message = HasGroupOverage(context.Principal, ResolveGroupsClaim(appOptions)) ? AdmissionOverageMessage : AdmissionRefusedMessage;
      var query = QueryString.Create("RemoteError", message);
      context.Response.Redirect(UriHelper.BuildRelative(
        context.Request.PathBase, "/Account/ExternalLogin", query));
      return Task.CompletedTask;
    };
  }

  internal static bool IsAdmitted(ClaimsPrincipal? principal, AppOptions appOptions)
  {
    if (appOptions.OidcRequiredGroups.Length == 0)
    {
      return true;
    }

    if (principal is null)
    {
      return false;
    }

    var groupsClaim = ResolveGroupsClaim(appOptions);
    foreach (var claimType in CandidateClaimTypes(groupsClaim))
    {
      if (principal.FindAll(claimType).Any(claim => appOptions.OidcRequiredGroups.Contains(claim.Value)))
      {
        return true;
      }
    }

    return false;
  }

  internal static bool IsConfigured(AppOptions appOptions) =>
    !string.IsNullOrWhiteSpace(appOptions.OidcAuthority) &&
    !string.IsNullOrWhiteSpace(appOptions.OidcClientId) &&
    !string.IsNullOrWhiteSpace(appOptions.OidcClientSecret) &&
    IsAuthorityValid(appOptions) &&
    ResolveScopes(appOptions).Contains("openid", StringComparer.OrdinalIgnoreCase);

  // The scopes are taken from config as-is, so blank entries are filtered and survivors trimmed.
  // An operator who lists only blank entries gets the documented default list, not an empty scope set.
  internal static string[] ResolveScopes(AppOptions appOptions)
  {
    var scopes = new List<string>();
    foreach (var scope in appOptions.OidcScopes)
    {
      var trimmed = scope?.Trim();
      if (!string.IsNullOrWhiteSpace(trimmed))
      {
        scopes.Add(trimmed);
      }
    }
    return scopes.Count == 0 ? [.. AppOptions.DefaultOidcScopes] : scopes.ToArray();
  }

  // The handler applies the inbound claim type map when it builds the identity, so a short claim
  // name can reach the principal under its long URI instead of the name the authority used. Both the
  // configured name and its mapped value are consulted rather than only the configured name.
  private static IEnumerable<string> CandidateClaimTypes(string groupsClaim)
  {
    yield return groupsClaim;

    if (JsonWebTokenHandler.DefaultInboundClaimTypeMap.TryGetValue(groupsClaim, out var mapped) &&
      !string.Equals(mapped, groupsClaim, StringComparison.Ordinal))
    {
      yield return mapped;
    }
  }

  // The hasgroups marker is Entra's signal for the groups claim only, so it is read only when the
  // resolved claim is the default groups claim. The _claim_names marker is read for whatever the
  // operator configured.
  private static bool HasGroupOverage(ClaimsPrincipal? principal, string groupsClaim)
  {
    if (principal is null)
    {
      return false;
    }

    if (string.Equals(groupsClaim, AppOptions.DefaultGroupsClaim, StringComparison.OrdinalIgnoreCase) &&
      principal.FindFirst(GroupOverageClaimType) is not null)
    {
      return true;
    }

    return principal.FindAll(ClaimNamesClaimType)
      .Any(claim => string.Equals(claim.Value?.Trim(), groupsClaim, StringComparison.OrdinalIgnoreCase));
  }

  // The handler builds the metadata address from the raw option string, while Uri.TryCreate trims
  // whitespace and reports an empty Query or Fragment for a bare delimiter, so the raw value is
  // checked before parsing.
  private static bool IsAuthorityValid(AppOptions appOptions) =>
    appOptions.OidcAuthority is { } authority &&
    !authority.Any(char.IsWhiteSpace) &&
    !authority.EndsWith('?') &&
    !authority.EndsWith('#') &&
    Uri.TryCreate(authority, UriKind.Absolute, out var uri) &&
    !string.IsNullOrEmpty(uri.Host) &&
    uri.Query.Length == 0 &&
    uri.Fragment.Length == 0 &&
    (uri.Scheme == Uri.UriSchemeHttps ||
      (!appOptions.OidcRequireHttpsMetadata && uri.Scheme == Uri.UriSchemeHttp));

  private static string ResolveGroupsClaim(AppOptions appOptions) =>
    string.IsNullOrWhiteSpace(appOptions.OidcGroupsClaim)
      ? AppOptions.DefaultGroupsClaim
      : appOptions.OidcGroupsClaim.Trim();
}
