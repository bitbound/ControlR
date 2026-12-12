using System.Net;
using ControlR.Web.Server.Tests.Helpers;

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
    await testServer.Services.CreateTestUser(tenant.Id, email: "sso-only@test.local");

    using var httpClient = await testServer.GetHttpClient();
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

    using var httpClient = await testServer.GetHttpClient();

    foreach (var url in new[]
    {
      "/Account/PasskeyCreationOptions",
      $"/Account/PasskeyRequestOptions?username={Uri.EscapeDataString(user.Email!)}"
    })
    {
      var response = await httpClient.PostAsync(url, content: null, TestContext.Current.CancellationToken);
      output.WriteLine($"{url} returned {(int)response.StatusCode} {response.StatusCode}.");
      Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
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
}
