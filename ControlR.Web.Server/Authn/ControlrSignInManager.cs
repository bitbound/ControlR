using System.Security.Claims;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Authentication;

namespace ControlR.Web.Server.Authn;

/// <summary>
/// Carries the authority's id_token from the external sign-in cookie onto the application cookie, so
/// sign-out can prove which provider session to end. The token lives exactly as long as the session
/// that was created with it.
/// </summary>
public class ControlrSignInManager(
  UserManager<AppUser> userManager,
  IHttpContextAccessor contextAccessor,
  IUserClaimsPrincipalFactory<AppUser> claimsFactory,
  IOptions<IdentityOptions> optionsAccessor,
  ILogger<SignInManager<AppUser>> logger,
  IAuthenticationSchemeProvider schemes,
  IUserConfirmation<AppUser> confirmation)
  : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
  public override async Task RefreshSignInAsync(AppUser user)
  {
    // Rebuilding this cookie from the user alone would drop the credential and device-scope claims.
    var current = await Context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
    var principal = current.Principal ?? Context.User;
    if (principal.HasClaim(claim => claim.Type == PrincipalClaimTypes.CredentialId))
    {
      return;
    }

    await base.RefreshSignInAsync(user);
  }

  public override async Task SignInWithClaimsAsync(
    AppUser user,
    AuthenticationProperties? authenticationProperties,
    IEnumerable<Claim> additionalClaims)
  {
    var properties = authenticationProperties ?? new AuthenticationProperties();

    // The method claim names the provider that admitted this session, so a local sign-in never picks
    // up a token from an external cookie left behind in the same browser.
    var signedInWithOidc = additionalClaims.Any(claim =>
      claim.Type == ClaimTypes.AuthenticationMethod &&
      string.Equals(claim.Value, OpenIdConnectRegistration.Scheme, StringComparison.Ordinal));

    if (signedInWithOidc && await ReadIdTokenAsync() is { } idToken)
    {
      properties.StoreTokens([new AuthenticationToken { Name = OidcSignOutService.IdTokenName, Value = idToken }]);
    }

    await base.SignInWithClaimsAsync(user, properties, additionalClaims);
  }

  private async Task<string?> ReadIdTokenAsync()
  {
    var external = await Context.AuthenticateAsync(IdentityConstants.ExternalScheme);
    if (external.Properties?.GetTokenValue(OidcSignOutService.IdTokenName) is { } externalToken)
    {
      return externalToken;
    }

    // A refresh reissues the application cookie, and by then the external cookie has usually expired.
    // The token already on the session is the one to keep.
    var current = await Context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
    return current.Properties?.GetTokenValue(OidcSignOutService.IdTokenName);
  }
}
