using ControlR.Web.Server.Options;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The OIDC registration is the whole of single sign-on, and its two failure modes are silent. Register
/// nothing and the login page shows no provider; register it without the email claim or against the wrong
/// sign-in scheme and the IdP round trip succeeds before <c>Account/ExternalLogin</c> fails to find an
/// identity to build an account from.
/// </summary>
public sealed class OpenIdConnectRegistrationTests
{
  private const string ExpectedDisplayName = "Corporate SSO";

  [Fact]
  public async Task AddControlrOpenIdConnect_WithAnyOptionMissing_RegistersNoProvider()
  {
    var withoutAuthority = CreateOptions(authority: " ");
    var withoutClientId = CreateOptions(clientId: null);
    var withoutSecret = CreateOptions(clientSecret: "");

    foreach (var appOptions in new[] { withoutAuthority, withoutClientId, withoutSecret })
    {
      var schemes = await GetRegisteredSchemesAsync(appOptions);
      Assert.DoesNotContain(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
    }
  }

  [Fact]
  public async Task AddControlrOpenIdConnect_WithEveryOptionSet_RegistersTheProvider()
  {
    var schemes = await GetRegisteredSchemesAsync(CreateOptions());

    var scheme = Assert.Single(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
    Assert.Equal(ExpectedDisplayName, scheme.DisplayName);
  }

  [Fact]
  public void Configure_HandsTheExternalCookieToIdentityAndAsksTheAuthorityForEmail()
  {
    var options = ConfigureFromOptions();

    Assert.Equal("https://idp.example.com/realms/controlr", options.Authority);
    Assert.Equal("controlr-client", options.ClientId);
    Assert.Equal("s3cret", options.ClientSecret);
    // Without the Identity external scheme the ticket lands somewhere GetExternalLoginInfoAsync
    // never looks, and the callback page reports a generic external-login error.
    Assert.Equal(IdentityConstants.ExternalScheme, options.SignInScheme);
    Assert.Equal("code", options.ResponseType);
    Assert.True(options.SaveTokens);
    Assert.True(options.GetClaimsFromUserInfoEndpoint);
    Assert.Contains("openid", options.Scope);
    Assert.Contains("email", options.Scope);
  }

  private static AppOptions CreateOptions(
    string? authority = "https://idp.example.com/realms/controlr",
    string? clientId = "controlr-client",
    string? clientSecret = "s3cret") =>
    new()
    {
      OidcAuthority = authority,
      OidcClientId = clientId,
      OidcClientSecret = clientSecret,
      OidcDisplayName = ExpectedDisplayName,
    };

  private static OpenIdConnectOptions ConfigureFromOptions()
  {
    var options = new OpenIdConnectOptions();
    OpenIdConnectRegistration.Configure(options, CreateOptions());
    return options;
  }

  private static async Task<IReadOnlyList<AuthenticationScheme>> GetRegisteredSchemesAsync(AppOptions appOptions)
  {
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddAuthentication().AddControlrOpenIdConnect(appOptions);

    var provider = services.BuildServiceProvider();
    return (await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync()).ToList();
  }
}
