using System.Net;
using System.Text.RegularExpressions;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Startup;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// An authority that asserts no address vouches for nothing, so the address typed into the form is
/// an unproven claim. Registering under it lets an admitted identity squat an address its owner has
/// never used, and the owner is then refused at their own first sign-in.
/// </summary>
public class ExternalLoginNoProviderEmailTests(ITestOutputHelper output)
{
  private const string CallbackUrl = "/Account/ExternalLogin?Action=LoginCallback&ReturnUrl=%2F";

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
  public async Task Callback_WhenProviderAssertsNoEmail_RefusesTheRegistration()
  {
    using var testServer = await CreateServer();
    var client = CreateClient(testServer);

    using var callback = await client.GetAsync(CallbackUrl, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
  }

  [Fact]
  public async Task Confirmation_WhenProviderAssertsNoEmail_CreatesNoAccount()
  {
    using var testServer = await CreateServer();
    var client = CreateClient(testServer);

    // A hand-built post, because the page no longer offers the form. The token comes from another
    // page on the same anonymous session, which is all the endpoint requires.
    var loginPage = await client.GetStringAsync("/Account/Login", TestContext.Current.CancellationToken);
    var form = new List<KeyValuePair<string, string>>
    {
      new("Input.Email", "victim@t.local"),
      new("_handler", "confirmation"),
    };
    form.AddRange(HiddenInputs(loginPage).Where(input => input.Key != "_handler"));

    using var response = await client.PostAsync(
      CallbackUrl,
      new FormUrlEncodedContent(form),
      TestContext.Current.CancellationToken);

    using var scope = testServer.Services.CreateScope();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    var created = await userManager.FindByEmailAsync("victim@t.local");

    Assert.Multiple(
      () => Assert.Equal(HttpStatusCode.OK, response.StatusCode),
      () => Assert.Null(created));
  }

  private static HttpClient CreateClient(TestWebServer testServer) =>
    testServer.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
      AllowAutoRedirect = false,
      HandleCookies = true,
    });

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

  private async Task<TestWebServer> CreateServer()
  {
    var state = FakeExternalLogin.CreateState(
      OpenIdConnectRegistration.Scheme,
      subject: "subject-without-email",
      email: null,
      idToken: null);

    return await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["Oidc:Authority"] = "https://idp.example.com/realms/controlr",
        ["Oidc:ClientId"] = "controlr-client",
        ["Oidc:ClientSecret"] = "s3cret",
        ["AppOptions:DisableEmailSending"] = "true",
      },
      configureServices: FakeExternalLogin.UseState(state));
  }
}
