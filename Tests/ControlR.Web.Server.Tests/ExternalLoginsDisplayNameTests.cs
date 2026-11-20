using System.Net;
using System.Text.RegularExpressions;
using ControlR.Web.Server.Startup;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The account page must label a linked external login with the provider's display name, the same
/// label the login page shows, rather than the raw authentication scheme name.
/// </summary>
public class ExternalLoginsDisplayNameTests(ITestOutputHelper output)
{
  private static readonly Regex _hiddenInputRegex = new(
    @"<input[^>]*type\s*=\s*""hidden""[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex _nameAttributeRegex = new(
    @"name\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex _valueAttributeRegex = new(
    @"value\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  [Fact]
  public async Task ExternalLogins_ShowsProviderDisplayName_NotSchemeName()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:OidcAuthority"] = "https://idp.example.com/realms/controlr",
        ["AppOptions:OidcClientId"] = "controlr-client",
        ["AppOptions:OidcClientSecret"] = "s3cret",
        ["AppOptions:OidcDisplayName"] = "Corporate SSO",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, "sso-linked@t.local");

    using (var scope = testServer.Services.CreateScope())
    {
      var userManager = scope.ServiceProvider.GetRequiredService<UserManager<Data.Entities.AppUser>>();
      var tracked = await userManager.FindByIdAsync(user.Id.ToString());
      Assert.NotNull(tracked);
      // The stored display name is deliberately stale so the assertion can only pass when the page
      // reads the live scheme display name, exactly as the login picker does.
      var addResult = await userManager.AddLoginAsync(
        tracked, new UserLoginInfo(OpenIdConnectRegistration.Scheme, "subject-123", "stale-name"));
      Assert.True(addResult.Succeeded);
    }

    using var client = await SignInAsync(testServer, user.Email!);
    var page = await client.GetStringAsync("/Account/Manage/ExternalLogins", TestContext.Current.CancellationToken);

    Assert.Contains("Corporate SSO", page, StringComparison.Ordinal);
  }

  private static IEnumerable<KeyValuePair<string, string>> HiddenInputs(string html)
  {
    // The page can carry more than one form (the external provider picker), each with its own
    // antiforgery token. Keep the first value per field so the login post carries a single token.
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (Match tag in _hiddenInputRegex.Matches(html))
    {
      var name = _nameAttributeRegex.Match(tag.Value);
      if (!name.Success || !seen.Add(name.Groups[1].Value))
      {
        continue;
      }

      var value = _valueAttributeRegex.Match(tag.Value);
      yield return new(name.Groups[1].Value, value.Success ? value.Groups[1].Value : string.Empty);
    }
  }

  private static async Task<HttpClient> SignInAsync(TestWebServer testServer, string email)
  {
    var client = testServer.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
      AllowAutoRedirect = false,
      HandleCookies = true,
    });

    var loginPage = await client.GetStringAsync("/Account/Login", TestContext.Current.CancellationToken);
    var form = new List<KeyValuePair<string, string>>
    {
      new("Input.Email", email),
      new("Input.Password", ServiceExtensions.TestUserPassword),
    };
    form.AddRange(HiddenInputs(loginPage));

    var response = await client.PostAsync(
      "/Account/Login", new FormUrlEncodedContent(form), TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    return client;
  }
}