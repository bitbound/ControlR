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
  public async Task AddControlrOpenIdConnect_WithHttpAuthority_RespectsRequireHttpsMetadata()
  {
    var httpsRequired = await GetRegisteredSchemesAsync(
      CreateOptions(authority: "http://keycloak.lan/realms/controlr"));
    Assert.DoesNotContain(httpsRequired, x => x.Name == OpenIdConnectRegistration.Scheme);

    var relaxed = await GetRegisteredSchemesAsync(
      CreateOptions(authority: "http://keycloak.lan/realms/controlr", requireHttpsMetadata: false));
    Assert.Contains(relaxed, x => x.Name == OpenIdConnectRegistration.Scheme);
  }

  [Fact]
  public async Task AddControlrOpenIdConnect_WithMalformedAuthority_RegistersNoProvider()
  {
    // A scheme-less or relative authority passes a presence-only check but cannot be used to fetch
    // metadata, so the gate rejects it instead of rendering a button that fails on first click.
    var schemeless = CreateOptions(authority: "keycloak.example.com/realms/controlr");
    var relative = CreateOptions(authority: "/realms/controlr");
    // The metadata document lives at a fixed path under the authority, so a query or fragment on the
    // authority itself is carried into that request and the discovery fails.
    var withQuery = CreateOptions(authority: "https://idp.example.com/realms/controlr?tenant=1");
    var withFragment = CreateOptions(authority: "https://idp.example.com/realms/controlr#realm");
    // The handler consumes the raw option string, while Uri.TryCreate trims whitespace and reports an
    // empty Query or Fragment for a bare delimiter, so these three parse yet break metadata discovery.
    var padded = CreateOptions(authority: " https://idp.example.com/realms/controlr ");
    var bareQuery = CreateOptions(authority: "https://idp.example.com/realms/controlr?");
    var bareFragment = CreateOptions(authority: "https://idp.example.com/realms/controlr#");

    foreach (var appOptions in new[] { schemeless, relative, withQuery, withFragment, padded, bareQuery, bareFragment })
    {
      var schemes = await GetRegisteredSchemesAsync(appOptions);
      Assert.DoesNotContain(schemes, x => x.Name == OpenIdConnectRegistration.Scheme);
    }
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
    Assert.True(options.UsePkce);
    Assert.True(options.RequireHttpsMetadata);
    // Identity reads the principal from the external cookie, not saved tokens, so persisting them
    // only leaks IdP tokens into the browser and risks blowing the header size budget.
    Assert.False(options.SaveTokens);
    Assert.True(options.GetClaimsFromUserInfoEndpoint);
    Assert.Contains("openid", options.Scope);
    Assert.Contains("email", options.Scope);

    var relaxed = ConfigureFromOptions(CreateOptions(requireHttpsMetadata: false));
    Assert.False(relaxed.RequireHttpsMetadata);
  }

  private static OpenIdConnectOptions ConfigureFromOptions(AppOptions? appOptions = null)
  {
    var options = new OpenIdConnectOptions();
    OpenIdConnectRegistration.Configure(options, appOptions ?? CreateOptions());
    return options;
  }

  private static AppOptions CreateOptions(
    string? authority = "https://idp.example.com/realms/controlr",
    string? clientId = "controlr-client",
    string? clientSecret = "s3cret",
    bool requireHttpsMetadata = true) =>
    new()
    {
      OidcAuthority = authority,
      OidcClientId = clientId,
      OidcClientSecret = clientSecret,
      OidcDisplayName = ExpectedDisplayName,
      OidcRequireHttpsMetadata = requireHttpsMetadata,
    };

  private static async Task<IReadOnlyList<AuthenticationScheme>> GetRegisteredSchemesAsync(AppOptions appOptions)
  {
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddAuthentication().AddControlrOpenIdConnect(appOptions);

    var provider = services.BuildServiceProvider();
    return (await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync()).ToList();
  }
}
