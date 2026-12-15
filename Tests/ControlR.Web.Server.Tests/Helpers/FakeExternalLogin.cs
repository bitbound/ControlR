using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// Stands in for the cookie an external provider writes after a round trip, so a test can drive the
/// external-login pages without an authority. The identity and the token set it hands back come from
/// the state the test registers.
/// </summary>
internal sealed class FakeExternalLoginState
{
  public required ClaimsPrincipal Principal { get; init; }
  public required AuthenticationProperties Properties { get; init; }
}

internal static class FakeExternalLogin
{
  public const string IdTokenName = "id_token";

  /// <summary>
  /// Builds the state the fake external sign-in hands back. A null address stands for an authority
  /// that asserts no email at all, and a null token stands for a sign-in that saved no provider token.
  /// </summary>
  public static FakeExternalLoginState CreateState(string loginProvider, string subject, string? email, string? idToken)
  {
    var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, subject) };
    if (email is not null)
    {
      claims.Add(new Claim(ClaimTypes.Email, email));
    }

    var properties = new AuthenticationProperties();
    properties.Items["LoginProvider"] = loginProvider;
    if (idToken is not null)
    {
      properties.StoreTokens([new AuthenticationToken { Name = IdTokenName, Value = idToken }]);
    }

    return new FakeExternalLoginState
    {
      Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "FakeExternal")),
      Properties = properties,
    };
  }

  /// <summary>
  /// Answers the external sign-in scheme from the registered state and leaves every other scheme to
  /// the real pipeline. The scheme provider snapshots its handler list when it is first resolved, so
  /// replacing the handler itself would not reach a host that has already built one.
  /// </summary>
  public static Action<IServiceCollection> UseState(FakeExternalLoginState state) => services =>
    services.AddScoped<IAuthenticationService>(provider => new FakeExternalAuthenticationService(
      new AuthenticationService(
        provider.GetRequiredService<IAuthenticationSchemeProvider>(),
        provider.GetRequiredService<IAuthenticationHandlerProvider>(),
        provider.GetRequiredService<IClaimsTransformation>(),
        provider.GetRequiredService<IOptions<AuthenticationOptions>>()),
      state));

  private sealed class FakeExternalAuthenticationService(IAuthenticationService inner, FakeExternalLoginState state)
    : IAuthenticationService
  {
    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
      scheme == IdentityConstants.ExternalScheme
        ? Task.FromResult(AuthenticateResult.Success(
          new AuthenticationTicket(state.Principal, state.Properties, IdentityConstants.ExternalScheme)))
        : inner.AuthenticateAsync(context, scheme);

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
      inner.ChallengeAsync(context, scheme, properties);

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
      inner.ForbidAsync(context, scheme, properties);

    public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
      inner.SignInAsync(context, scheme, principal, properties);

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
      inner.SignOutAsync(context, scheme, properties);
  }
}
