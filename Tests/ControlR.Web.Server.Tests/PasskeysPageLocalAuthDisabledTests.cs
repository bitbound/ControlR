using System.Net;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The passkey ceremony endpoints refuse an instance that has turned local credentials off, so the page
/// that offers to start one has to agree with them. Listing, renaming and removing a credential that
/// already exists stays open, because none of those creates a local sign-in method.
/// </summary>
public class PasskeysPageLocalAuthDisabledTests(ITestOutputHelper output)
{
  private const string PatSecret = "0123456789abcdef0123456789abcdef";

  [Fact]
  public async Task Passkeys_WhenLocalAuthDisabled_ShowsNoAddAffordanceAndNoPasskeys()
  {
    using var testServer = await CreateServer();
    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, "no-passkeys@t.local");

    using var client = await CreateAuthenticatedClient(testServer, user);
    using var response = await client.GetAsync("/Account/Manage/Passkeys", TestContext.Current.CancellationToken);
    var page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    Assert.Multiple(
      () => Assert.Equal(HttpStatusCode.OK, response.StatusCode),
      () => Assert.DoesNotContain("Add a passkey", page, StringComparison.Ordinal),
      () => Assert.DoesNotContain("Add a new passkey", page, StringComparison.Ordinal));
  }

  [Fact]
  public async Task Passkeys_WhenLocalAuthDisabled_ListsExistingPasskeysWithRenameAndDelete()
  {
    // The in-memory provider cannot read back the owned passkey data the Identity store writes.
    using var testServer = await CreateServer(useInMemoryDatabase: false);
    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, "has-passkey@t.local");
    await AddPasskey(testServer, user, "Existing key");

    using var client = await CreateAuthenticatedClient(testServer, user);
    using var response = await client.GetAsync("/Account/Manage/Passkeys", TestContext.Current.CancellationToken);
    var page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    Assert.Multiple(
      () => Assert.Equal(HttpStatusCode.OK, response.StatusCode),
      () => Assert.Contains("Existing key", page, StringComparison.Ordinal),
      () => Assert.Contains("Account/Manage/RenamePasskey", page, StringComparison.Ordinal),
      () => Assert.Contains("Delete", page, StringComparison.Ordinal),
      () => Assert.DoesNotContain("Add a passkey", page, StringComparison.Ordinal),
      () => Assert.DoesNotContain("Add a new passkey", page, StringComparison.Ordinal));
  }

  [Fact]
  public async Task Passkeys_WhenLocalAuthEnabled_StillOffersTheAddForm()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:DisableEmailSending"] = "true",
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var user = await testServer.Services.CreateTestUser(tenant.Id, "local-passkeys@t.local");

    using var client = await CreateAuthenticatedClient(testServer, user);
    var page = await client.GetStringAsync("/Account/Manage/Passkeys", TestContext.Current.CancellationToken);

    Assert.Contains("Add a passkey", page, StringComparison.Ordinal);
  }

  private static async Task AddPasskey(TestWebServer testServer, AppUser user, string name)
  {
    using var scope = testServer.Services.CreateScope();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    var tracked = await userManager.FindByIdAsync(user.Id.ToString());
    Assert.NotNull(tracked);

    var passkey = new UserPasskeyInfo(
      credentialId: [1, 2, 3, 4],
      publicKey: [5, 6, 7, 8],
      createdAt: testServer.TimeProvider.GetUtcNow(),
      signCount: 0,
      transports: ["internal"],
      isUserVerified: true,
      isBackupEligible: false,
      isBackedUp: false,
      attestationObject: [9],
      clientDataJson: [10])
    {
      Name = name,
    };

    var result = await userManager.AddOrUpdatePasskeyAsync(tracked, passkey);
    Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(x => x.Description)));
  }

  private static async Task<HttpClient> CreateAuthenticatedClient(TestWebServer testServer, AppUser user)
  {
    var tokenId = Guid.NewGuid();
    using (var scope = testServer.Services.CreateScope())
    {
      var tokenManager = scope.ServiceProvider.GetRequiredService<IPersonalAccessTokenManager>();
      var result = await tokenManager.CreateTokenWithKey(
        tokenId,
        PatSecret,
        "passkeys-page-test",
        user.Id,
        PersonalAccessTokenPermissionMode.InheritOwner);
      Assert.True(result.IsSuccess);
    }

    var client = testServer.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
      AllowAutoRedirect = false,
      HandleCookies = true,
    });
    client.DefaultRequestHeaders.Add(
      PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName,
      $"{Convert.ToHexString(tokenId.ToByteArray())}:{PatSecret}");
    return client;
  }

  private async Task<TestWebServer> CreateServer(bool useInMemoryDatabase = true) =>
    await TestWebServerBuilder.CreateTestServer(
      output,
      useInMemoryDatabase: useInMemoryDatabase,
      settings: new Dictionary<string, string?>
      {
        ["AppOptions:DisableLocalAuth"] = "true",
        ["AppOptions:DisableEmailSending"] = "true",
      });
}
