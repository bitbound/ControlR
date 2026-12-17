using System.Net;
using System.Text.RegularExpressions;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Match = System.Text.RegularExpressions.Match;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Pins that a statically rendered page sees the same permission grants as an interactive one.
/// </summary>
/// <remarks>
/// <para>
/// Identity pages render server-side on purpose, so Blazor WebAssembly never loads and the app shell is
/// built from the server principal. The nav's tenant and server admin sections are gated on
/// <c>controlr:client-policy</c> claims, which are a server-side decision rather than stored Identity
/// claims. These tests go through the real pipeline because that claim set is only present or absent
/// once a whole request has been authenticated and rendered.
/// </para>
/// <para>
/// The plain-user test is what stops the section from being fixed by simply always rendering it.
/// </para>
/// </remarks>
public class ServerRenderedNavVisibilityTests(ITestOutputHelper testOutput)
{
  private const string FlashAssistLink = "Flash Assist";
  private const string NavChromeMarker = "mud-navmenu";
  private const string ScriptsLink = "Scripts";
  private const string ServerAdminHeading = "Server Admin";
  private const string ServerServiceAccountsLink = "Server Service Accounts";
  private const string TenantAdminHeading = "Tenant Admin";
  private const string TenantServiceAccountsLink = "Tenant Service Accounts";

  private static readonly Regex _hiddenTypeRegex = new(@"type\s*=\s*""hidden""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex _inputTagRegex = new(@"<input([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex _nameAttributeRegex = new(@"name\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex _valueAttributeRegex = new(@"value\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  [Fact]
  public async Task AccountManage_HidesExperimentalFeatureLinks_WhenFlagsDisabled()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      testOutput,
      settings: new Dictionary<string, string?>
      {
        ["ExperimentalFeatures:EnableScripting"] = "false",
        ["ExperimentalFeatures:EnableFlashAssist"] = "false",
      });
    var tenant = await testServer.Services.CreateTestTenant();
    await testServer.Services.CreateTestUser(tenant.Id, $"seed-{Guid.NewGuid():N}@t.local");
    var email = $"experimental-off-{Guid.NewGuid():N}@t.local";
    await testServer.Services.CreateTestUser(tenant.Id, email, PermissionPresets.TenantAdministrator, PermissionPresets.ServerAdministrator);

    using var client = await SignInAsync(testServer, email);
    var nav = NavFromChrome(await client.GetStringAsync("/Account/Manage", TestContext.Current.CancellationToken));

    Assert.Multiple(
      () => Assert.DoesNotContain(ScriptsLink, nav, StringComparison.Ordinal),
      () => Assert.DoesNotContain(FlashAssistLink, nav, StringComparison.Ordinal));
  }

  [Fact]
  public async Task AccountManage_OmitsTenantAdminSection_ForPlainUser()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(testOutput);
    var tenant = await testServer.Services.CreateTestTenant();
    // The first account in a fresh app is promoted to server administrator, so seed a throwaway
    // to leave the subject's grants coming only from the presets named below.
    await testServer.Services.CreateTestUser(tenant.Id, $"seed-{Guid.NewGuid():N}@t.local");
    var email = $"plain-{Guid.NewGuid():N}@t.local";
    await testServer.Services.CreateTestUser(tenant.Id, email);

    using var client = await SignInAsync(testServer, email);
    var page = await client.GetStringAsync("/Account/Manage", TestContext.Current.CancellationToken);

    var nav = NavFromChrome(page);

    Assert.Multiple(
      () => Assert.Contains("Account", page, StringComparison.Ordinal),
      () => Assert.DoesNotContain(TenantAdminHeading, nav, StringComparison.Ordinal),
      () => Assert.DoesNotContain(TenantServiceAccountsLink, nav, StringComparison.Ordinal));
  }

  [Fact]
  public async Task AccountManage_RendersWithoutGrants_WhenPolicyProjectionFails()
  {
    var evaluator = new Mock<IPermissionEvaluator>();
    evaluator
      .Setup(x => x.GetGrantedPolicies(It.IsAny<PrincipalDescriptor>(), It.IsAny<CancellationToken>()))
      .ThrowsAsync(new InvalidOperationException("permission store unavailable"));
    // Live evaluation stays healthy, so the hidden links must come from the projection fallback
    // failing closed, not from a broken evaluator.
    evaluator
      .Setup(x => x.EvaluateMany(
        It.IsAny<PrincipalDescriptor>(),
        It.IsAny<IReadOnlyCollection<string>>(),
        It.IsAny<ResourceDescriptor>(),
        It.IsAny<CancellationToken>()))
      .ReturnsAsync(new Dictionary<string, PermissionEvaluationResult>
      {
        [PermissionNames.TenantScriptsRead] = PermissionEvaluationResult.Allow("test", "Tenant")
      });

    using var testServer = await TestWebServerBuilder.CreateTestServer(
      testOutput,
      configureServices: services =>
      {
        services.RemoveAll<IPermissionEvaluator>();
        services.AddScoped(_ => evaluator.Object);
      });

    var tenant = await testServer.Services.CreateTestTenant();
    var email = $"projection-failure-{Guid.NewGuid():N}@t.local";
    await testServer.Services.CreateTestUser(tenant.Id, email, PermissionPresets.TenantAdministrator);

    using var client = await SignInAsync(testServer, email);
    using var response = await client.GetAsync("/Account/Manage", TestContext.Current.CancellationToken);
    var page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    var nav = response.IsSuccessStatusCode ? NavFromChrome(page) : string.Empty;

    Assert.Multiple(
      () => Assert.True(response.IsSuccessStatusCode, $"Expected the page to render, got {(int)response.StatusCode}."),
      () => Assert.DoesNotContain(TenantAdminHeading, nav, StringComparison.Ordinal),
      () => Assert.DoesNotContain(ScriptsLink, nav, StringComparison.Ordinal));
  }

  [Fact]
  public async Task AccountManage_ShowsExperimentalFeatureLinks_WhenFlagsEnabled()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(testOutput);
    var tenant = await testServer.Services.CreateTestTenant();
    await testServer.Services.CreateTestUser(tenant.Id, $"seed-{Guid.NewGuid():N}@t.local");
    var email = $"experimental-on-{Guid.NewGuid():N}@t.local";
    await testServer.Services.CreateTestUser(tenant.Id, email, PermissionPresets.TenantAdministrator, PermissionPresets.ServerAdministrator);

    using var client = await SignInAsync(testServer, email);
    var nav = NavFromChrome(await client.GetStringAsync("/Account/Manage", TestContext.Current.CancellationToken));

    Assert.Multiple(
      () => Assert.Contains(ScriptsLink, nav, StringComparison.Ordinal),
      () => Assert.Contains(FlashAssistLink, nav, StringComparison.Ordinal));
  }

  [Fact]
  public async Task AccountManage_ShowsServerAdminSection_ForServerAdministrator()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(testOutput);
    var tenant = await testServer.Services.CreateTestTenant();
    var email = $"server-admin-{Guid.NewGuid():N}@t.local";
    await testServer.Services.CreateTestUser(tenant.Id, email, PermissionPresets.ServerAdministrator);

    using var client = await SignInAsync(testServer, email);
    var nav = NavFromChrome(await client.GetStringAsync("/Account/Manage", TestContext.Current.CancellationToken));

    Assert.Multiple(
      () => Assert.Contains(ServerAdminHeading, nav, StringComparison.Ordinal),
      () => Assert.Contains(ServerServiceAccountsLink, nav, StringComparison.Ordinal));
  }

  [Fact]
  public async Task AccountManage_ShowsTenantAdminSection_ForTenantAdministrator()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(testOutput);
    var tenant = await testServer.Services.CreateTestTenant();
    await testServer.Services.CreateTestUser(tenant.Id, $"seed-{Guid.NewGuid():N}@t.local");
    var email = $"admin-{Guid.NewGuid():N}@t.local";
    await testServer.Services.CreateTestUser(tenant.Id, email, PermissionPresets.TenantAdministrator);

    using var client = await SignInAsync(testServer, email);
    var nav = NavFromChrome(await client.GetStringAsync("/Account/Manage", TestContext.Current.CancellationToken));

    Assert.Multiple(
      () => Assert.Contains(TenantAdminHeading, nav, StringComparison.Ordinal),
      () => Assert.Contains(TenantServiceAccountsLink, nav, StringComparison.Ordinal));
  }

  private static IEnumerable<KeyValuePair<string, string>> HiddenInputs(string html)
  {
    foreach (Match tag in _inputTagRegex.Matches(html))
    {
      var attributes = tag.Groups[1].Value;
      if (!_hiddenTypeRegex.IsMatch(attributes))
      {
        continue;
      }

      var name = _nameAttributeRegex.Match(attributes);
      if (!name.Success)
      {
        continue;
      }

      var value = _valueAttributeRegex.Match(attributes);
      yield return new(name.Groups[1].Value, value.Success ? value.Groups[1].Value : string.Empty);
    }
  }

  /// <summary>
  /// The rendered markup from the nav's first element to the end of the document. Scoping link-label
  /// checks here keeps the page head's asset manifest, which lists component file names, out of the
  /// compared text.
  /// </summary>
  private static string NavFromChrome(string html)
  {
    var start = html.IndexOf(NavChromeMarker, StringComparison.Ordinal);
    Assert.True(start >= 0, "Expected the nav to render, but the nav chrome marker was absent.");
    return html[start..];
  }

  /// <summary>
  /// Signs in through the real login form so the cookie this client carries is the one a browser would
  /// carry. The antiforgery field and the form's handler field are scraped from the rendered page.
  /// </summary>
  private static async Task<HttpClient> SignInAsync(TestWebServer testServer, string email)
  {
    var client = testServer.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
      AllowAutoRedirect = false,
      HandleCookies = true,
    });

    var loginPage = await client.GetStringAsync("/Account/Login", TestContext.Current.CancellationToken);
    var form = new List<KeyValuePair<string, string>>(
    [
      new("Input.Email", email),
      new("Input.Password", ServiceExtensions.TestUserPassword),
    ]);
    form.AddRange(HiddenInputs(loginPage));

    var response = await client.PostAsync(
      "/Account/Login",
      new FormUrlEncodedContent(form),
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    Assert.DoesNotContain("Account/Login", response.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);
    return client;
  }
}
