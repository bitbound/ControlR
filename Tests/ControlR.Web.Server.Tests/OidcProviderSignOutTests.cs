using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ControlR.Web.Server.Startup;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Clearing the ControlR cookie leaves the provider session standing, so the next person at a shared
/// workstation clicks the single sign-on button and re-enters as the previous user with no credential
/// prompt. Sign-out has to leave for the authority's end-session endpoint carrying the id_token that
/// proves which session to end.
/// </summary>
public class OidcProviderSignOutTests(ITestOutputHelper output)
{
  private const string Authority = "https://idp.example.com/realms/controlr";
  private const string EndSessionEndpoint = $"{Authority}/protocol/openid-connect/logout";
  private const string IdToken = "fake-id-token";

  private static readonly Regex _inputTagRegex = new(
    @"<input([^>]*)>",
    RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex _nameAttributeRegex = new(
    @"name\s*=\s*""([^""]*)""",
    RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex _valueAttributeRegex = new(
    @"value\s*=\s*""([^""]*)""",
    RegexOptions.IgnoreCase | RegexOptions.Compiled);

  [Fact]
  public async Task Logout_AfterProviderSignIn_RedirectsToTheEndSessionEndpoint()
  {
    var state = FakeExternalLogin.CreateState(
      OpenIdConnectRegistration.Scheme,
      subject: "subject-with-email",
      email: "sso-user@t.local",
      idToken: IdToken);

    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["Oidc:Authority"] = Authority,
        ["Oidc:ClientId"] = "controlr-client",
        ["Oidc:ClientSecret"] = "s3cret",
        ["AppOptions:DisableEmailSending"] = "true",
      },
      configureServices: services =>
      {
        FakeExternalLogin.UseState(state)(services);
        services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectRegistration.Scheme, options =>
        {
          var backchannel = new HttpClient(new DiscoveryDocumentHandler());
          options.Backchannel = backchannel;
          options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
            $"{Authority}/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(backchannel) { RequireHttps = false });
        });
      });

    var client = testServer.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
      AllowAutoRedirect = false,
      HandleCookies = true,
    });

    var callbackPage = await client.GetStringAsync(
      "/Account/ExternalLogin?Action=LoginCallback&ReturnUrl=%2F",
      TestContext.Current.CancellationToken);

    var confirmationForm = new List<KeyValuePair<string, string>> { new("Input.Email", "sso-user@t.local") };
    confirmationForm.AddRange(HiddenInputs(callbackPage));

    using var registration = await client.PostAsync(
      "/Account/ExternalLogin?Action=LoginCallback&ReturnUrl=%2F",
      new FormUrlEncodedContent(confirmationForm),
      TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Redirect, registration.StatusCode);

    // The sign-out form posts an antiforgery token, and the token has to be issued to the session
    // that is signing out.
    var signedInPage = await client.GetStringAsync("/Account/Login", TestContext.Current.CancellationToken);
    var logoutForm = new List<KeyValuePair<string, string>> { new("ReturnUrl", string.Empty) };
    logoutForm.AddRange(HiddenInputs(signedInPage));

    using var logout = await client.PostAsync(
      "/Account/Logout",
      new FormUrlEncodedContent(logoutForm),
      TestContext.Current.CancellationToken);

    var location = logout.Headers.Location?.ToString() ?? string.Empty;

    Assert.Multiple(
      () => Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode),
      () => Assert.StartsWith(EndSessionEndpoint, location, StringComparison.Ordinal),
      () => Assert.Contains($"id_token_hint={IdToken}", location, StringComparison.Ordinal));

    using var afterLogout = await client.GetAsync("/Account/Manage", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Redirect, afterLogout.StatusCode);
  }

  private static IEnumerable<KeyValuePair<string, string>> HiddenInputs(string html)
  {
    // The page can carry more than one form, each with its own antiforgery token. Keep the first
    // value per field so the post carries a single token.
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (Match tag in _inputTagRegex.Matches(html))
    {
      var attributes = tag.Groups[1].Value;
      if (!attributes.Contains("hidden", StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }

      var name = _nameAttributeRegex.Match(attributes);
      if (!name.Success || !seen.Add(name.Groups[1].Value))
      {
        continue;
      }

      var value = _valueAttributeRegex.Match(attributes);
      yield return new(name.Groups[1].Value, value.Success ? value.Groups[1].Value : string.Empty);
    }
  }

  private sealed class DiscoveryDocumentHandler : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var document = new StringContent(
        $$"""
        {
          "issuer": "{{Authority}}",
          "authorization_endpoint": "{{Authority}}/protocol/openid-connect/auth",
          "token_endpoint": "{{Authority}}/protocol/openid-connect/token",
          "jwks_uri": "{{Authority}}/protocol/openid-connect/certs",
          "end_session_endpoint": "{{EndSessionEndpoint}}"
        }
        """,
        Encoding.UTF8,
        "application/json");

      return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = document });
    }
  }
}
