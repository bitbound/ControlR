using System.Security.Claims;
using ControlR.Web.Server.Authn;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace ControlR.Web.Server.Startup;

/// <summary>
/// Registers a generic OpenID Connect provider so an instance can hand sign-in to an external
/// identity provider such as Entra, Okta, Authentik, or Keycloak. The configuration is instance-wide,
/// matching the GitHub and Microsoft registrations in <see cref="AuthenticationRegistrationExtensions"/>.
/// An identity the provider admits creates an account on first sign-in, independent of the public
/// registration setting, which cannot be enabled alongside single sign-on. <see cref="OidcAdmissionGate"/>
/// decides which identities the provider vouches for.
/// </summary>
internal static class OpenIdConnectRegistration
{
  internal const string Scheme = "ControlR.Oidc";

  internal static AuthenticationBuilder AddControlrOpenIdConnect(
    this AuthenticationBuilder builder,
    OidcOptions oidcOptions)
  {
    if (!OidcConfigurationRules.IsConfigured(oidcOptions))
    {
      return builder;
    }

    return builder.AddOpenIdConnect(
      Scheme,
      oidcOptions.DisplayName,
      options => Configure(options, oidcOptions));
  }

  internal static void Configure(OpenIdConnectOptions options, OidcOptions oidcOptions)
  {
    options.Authority = oidcOptions.Authority;
    options.ClientId = oidcOptions.ClientId;
    options.ClientSecret = oidcOptions.ClientSecret;
    options.SignInScheme = IdentityConstants.ExternalScheme;
    options.ResponseType = "code";
    // Pinned explicitly so a future framework default change cannot silently drop the code challenge.
    options.UsePkce = true;
    options.RequireHttpsMetadata = oidcOptions.RequireHttpsMetadata;
    options.GetClaimsFromUserInfoEndpoint = true;
    // Sign-out has to end the provider session, and the id_token is what proves which session to end.
    // Only that one token is kept. SaveTokens would put the access and refresh tokens in the browser
    // as well, which is what the earlier decision to leave it off was about.
    options.Events.OnTokenResponseReceived = context =>
    {
      if (context.Properties is { } properties && context.TokenEndpointResponse?.IdToken is { Length: > 0 } idToken)
      {
        properties.StoreTokens([new AuthenticationToken { Name = OidcSignOutService.IdTokenName, Value = idToken }]);
      }
      return Task.CompletedTask;
    };
    // The operator controls the scope list through Scopes. The server does not add a membership
    // scope on its own: an authority that releases membership only on a requested scope needs that
    // scope listed, and an authority that rejects an unknown scope must not be asked for one.
    options.Scope.Clear();
    foreach (var scope in OidcConfigurationRules.ResolveScopes(oidcOptions))
    {
      options.Scope.Add(scope);
    }
    var groupsClaim = OidcConfigurationRules.ResolveGroupsClaim(oidcOptions);

    // Issuer and audience validation come from the authority metadata, so only the claim-type
    // mappings are set here. Mutate this object rather than replacing it wholesale.
    options.TokenValidationParameters.NameClaimType = "name";
    options.TokenValidationParameters.RoleClaimType = "role";
    options.ClaimActions.MapJsonKey(ClaimTypes.Email, "email");
    options.ClaimActions.MapJsonKey(OidcAdmissionGate.EmailVerifiedClaimType, OidcAdmissionGate.EmailVerifiedClaimType);
    options.ClaimActions.MapJsonKey(ClaimTypes.Name, "name");
    options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
    // The userinfo document is read only through these actions, so the configured name has to be
    // mapped explicitly or the admission check never sees it. The same holds for the overage marker.
    options.ClaimActions.MapJsonKey(groupsClaim, groupsClaim);
    options.ClaimActions.MapJsonKey(OidcAdmissionGate.GroupOverageClaimType, OidcAdmissionGate.GroupOverageClaimType);

    options.Events.OnTicketReceived = context => OidcAdmissionGate.HandleTicketReceived(context, oidcOptions);
  }
}