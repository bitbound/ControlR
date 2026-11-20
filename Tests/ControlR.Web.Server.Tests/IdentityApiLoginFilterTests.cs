using System.Net;
using System.Net.Http.Json;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity.Data;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The mapped Identity API issues bearer tokens from a local password, so it is a sign-in path of its
/// own and has to honor the local authentication switch independently of the interactive-login action.
/// </summary>
public class IdentityApiLoginFilterTests(ITestOutputHelper output)
{
  [Fact]
  public async Task Login_WhenLocalAuthDisabled_ReturnsNotFound()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:EnableInteractiveBearerLogin"] = "true",
        ["AppOptions:DisableLocalAuth"] = "true",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, email: "sso-only@test.local");

    using var httpClient = await testServer.GetHttpClient();
    var request = new LoginRequest { Email = user.Email!, Password = ServiceExtensions.TestUserPassword };

    var response = await httpClient.PostAsJsonAsync(
      $"{HttpConstants.Internal.AuthEndpoint}/login",
      request,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Fact]
  public async Task Login_WhenLocalAuthEnabled_ReturnsBearerToken()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:EnableInteractiveBearerLogin"] = "true",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, email: "local@test.local");

    using var httpClient = await testServer.GetHttpClient();
    var request = new LoginRequest { Email = user.Email!, Password = ServiceExtensions.TestUserPassword };

    var response = await httpClient.PostAsJsonAsync(
      $"{HttpConstants.Internal.AuthEndpoint}/login",
      request,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    Assert.Contains("accessToken", body, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task Login_WithTrailingSlash_WhenLocalAuthDisabled_ReturnsNotFound()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:EnableInteractiveBearerLogin"] = "true",
        ["AppOptions:DisableLocalAuth"] = "true",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, email: "slash@test.local");

    using var httpClient = await testServer.GetHttpClient();
    var request = new LoginRequest { Email = user.Email!, Password = ServiceExtensions.TestUserPassword };

    var response = await httpClient.PostAsJsonAsync(
      $"{HttpConstants.Internal.AuthEndpoint}/login/",
      request,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }
}
