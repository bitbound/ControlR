using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.Extensions;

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
  internal const string AdmissionRefusedMessage =
    "This account is not a member of any group authorized to sign in to this server. Contact your administrator.";

  internal const string GroupClaimType = "groups";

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
    options.Scope.Clear();
    options.Scope.Add("openid");
    options.Scope.Add("profile");
    // Requested explicitly rather than left to an IdP default, because the account pages need the
    // email claim and an authority that omits it leaves the sign-up form blank.
    options.Scope.Add("email");
    // Issuer and audience validation come from the authority metadata, so only the claim-type
    // mappings are set here. Mutate this object rather than replacing it wholesale.
    options.TokenValidationParameters.NameClaimType = "name";
    options.TokenValidationParameters.RoleClaimType = "role";
    options.ClaimActions.MapJsonKey(ClaimTypes.Email, "email");
    options.ClaimActions.MapJsonKey(ClaimTypes.Name, "name");
    options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
    options.ClaimActions.MapJsonKey(GroupClaimType, "groups");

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
      var query = QueryString.Create("RemoteError", AdmissionRefusedMessage);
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

    return principal is not null &&
      principal.FindAll(GroupClaimType).Any(claim => appOptions.OidcRequiredGroups.Contains(claim.Value));
  }

  internal static bool IsConfigured(AppOptions appOptions) =>
    !string.IsNullOrWhiteSpace(appOptions.OidcAuthority) &&
    !string.IsNullOrWhiteSpace(appOptions.OidcClientId) &&
    !string.IsNullOrWhiteSpace(appOptions.OidcClientSecret) &&
    IsAuthorityValid(appOptions);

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
}
