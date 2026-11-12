using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace ControlR.Web.Server.Startup;

/// <summary>
/// Registers a generic OpenID Connect provider so an instance can hand sign-in to an external
/// identity provider such as Entra, Okta, Authentik, or Keycloak. The configuration is instance-wide,
/// matching the GitHub and Microsoft registrations in <see cref="AuthenticationRegistrationExtensions"/>.
/// Signing in an already-linked user works regardless of the public registration setting, because
/// <c>SignInManager.ExternalLoginSignInAsync</c> runs before <c>UserCreator</c> consults it. A first
/// sign-in from an address the server has never seen is a registration and is refused while public
/// registration is off.
/// </summary>
internal static class OpenIdConnectRegistration
{
  internal const string Scheme = "ControlR.Oidc";

  internal static bool IsConfigured(AppOptions appOptions) =>
    !string.IsNullOrWhiteSpace(appOptions.OidcAuthority) &&
    !string.IsNullOrWhiteSpace(appOptions.OidcClientId) &&
    !string.IsNullOrWhiteSpace(appOptions.OidcClientSecret);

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
    // The external-login cookie is what carries the token through to Identity's
    // GetExternalLoginInfoAsync, and the framework leaves this off to keep that cookie small.
    options.SaveTokens = true;
    options.GetClaimsFromUserInfoEndpoint = true;
    options.Scope.Clear();
    options.Scope.Add("openid");
    options.Scope.Add("profile");
    // Requested explicitly rather than left to an IdP default, because the account pages need the
    // email claim and an authority that omits it leaves the sign-up form blank.
    options.Scope.Add("email");
    options.TokenValidationParameters.NameClaimType = "name";
    options.TokenValidationParameters.RoleClaimType = "role";
    options.ClaimActions.MapJsonKey(ClaimTypes.Email, "email");
    options.ClaimActions.MapJsonKey(ClaimTypes.Name, "name");
    options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
  }
}
