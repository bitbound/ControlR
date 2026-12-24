using System.Net;
using System.Text.RegularExpressions;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The passkey ceremony endpoints answer whether an account holds a passkey, so an instance that has
/// refused local credentials must not keep answering them.
/// </summary>
public class PasskeyCeremonyEndpointTests(ITestOutputHelper output)
{
  [Fact]
  public async Task PasskeyCreationOptions_WhenLocalAuthDisabled_ReturnsNotFound()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:DisableLocalAuth"] = "true",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, email: "sso-only@test.local");

    // Authorization runs before the handler, so only a full session reaches the DisableLocalAuth
    // check. An anonymous or credential session is refused by the policy first.
    using var httpClient = await CreateAuthenticatedClient(testServer, user);
    var response = await httpClient.PostAsync(
      "/Account/PasskeyCreationOptions",
      content: null,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Fact]
  public async Task PasskeyEndpoints_WhenLocalAuthEnabled_AreNotRefused()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, email: "local@test.local");

    // The creation endpoint requires a full session and an antiforgery token. Request options
    // serves sign-in, so its client stays anonymous.
    using var httpClient = await CreateAuthenticatedClient(testServer, user);
    await AddAntiforgeryAsync(httpClient);
    var creationResponse = await httpClient.PostAsync(
      "/Account/PasskeyCreationOptions",
      content: null,
      TestContext.Current.CancellationToken);
    output.WriteLine($"/Account/PasskeyCreationOptions returned {(int)creationResponse.StatusCode} {creationResponse.StatusCode}.");
    Assert.True(creationResponse.IsSuccessStatusCode);

    using var anonClient = await testServer.GetHttpClient();
    var requestOptionsUrl = $"/Account/PasskeyRequestOptions?username={Uri.EscapeDataString(user.Email!)}";
    var requestOptionsResponse = await anonClient.PostAsync(requestOptionsUrl, content: null, TestContext.Current.CancellationToken);
    output.WriteLine($"{requestOptionsUrl} returned {(int)requestOptionsResponse.StatusCode} {requestOptionsResponse.StatusCode}.");
    Assert.NotEqual(HttpStatusCode.NotFound, requestOptionsResponse.StatusCode);
  }

  [Fact]
  public async Task PasskeyRequestOptions_WhenLocalAuthDisabled_ReturnsNotFound()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:DisableLocalAuth"] = "true",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, email: "sso-only@test.local");

    using var httpClient = await testServer.GetHttpClient();
    var response = await httpClient.PostAsync(
      $"/Account/PasskeyRequestOptions?username={Uri.EscapeDataString(user.Email!)}",
      content: null,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  private static async Task AddAntiforgeryAsync(HttpClient client)
  {
    var loginResponse = await client.GetAsync("/Account/Login", TestContext.Current.CancellationToken);
    var loginHtml = await loginResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    var input = Regex.Match(loginHtml, @"<input[^>]*name=""__RequestVerificationToken""[^>]*>");
    var token = Regex.Match(input.Value, @"value=""([^""]*)""");
    Assert.True(token.Success);

    var antiforgeryCookies = string.Join(
      "; ",
      loginResponse.Headers.NonValidated["Set-Cookie"]
        .Select(raw => raw.Split(';')[0])
        .Where(pair => pair?.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal) == true));
    Assert.False(string.IsNullOrEmpty(antiforgeryCookies));

    var identityCookies = client.DefaultRequestHeaders.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : string.Empty;
    client.DefaultRequestHeaders.Remove("Cookie");
    client.DefaultRequestHeaders.Add("Cookie", $"{identityCookies}; {antiforgeryCookies}");
    client.DefaultRequestHeaders.Add("RequestVerificationToken", token.Groups[1].Value);
  }

  private static async Task<HttpClient> CreateAuthenticatedClient(TestWebServer testServer, AppUser user)
  {
    using var scope = testServer.Services.CreateScope();
    var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;

    var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>();
    await signInManager.SignInAsync(user, isPersistent: false);

    var cookieHeader = string.Join(
      "; ",
      httpContext.Response.Headers.SetCookie.Select(cookie => cookie?.Split(';')[0] ?? string.Empty));
    Assert.False(string.IsNullOrWhiteSpace(cookieHeader));

    var client = testServer.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
      AllowAutoRedirect = false,
      HandleCookies = false,
    });
    client.DefaultRequestHeaders.Add("Cookie", cookieHeader);
    return client;
  }
}
