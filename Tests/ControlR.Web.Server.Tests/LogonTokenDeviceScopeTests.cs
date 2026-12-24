using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class LogonTokenDeviceScopeTests(ITestOutputHelper testOutput)
{
  private static readonly Regex _hiddenTypeRegex = new(@"type\s*=\s*""hidden""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex _inputTagRegex = new(@"<input([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex _nameAttributeRegex = new(@"name\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  private static readonly Regex _valueAttributeRegex = new(@"value\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task LogonTokenSession_CannotManagePersonalAccessTokens()
  {
    // The logon token's application cookie must not reach the self-PAT endpoints. The token's
    // grants are device-scoped, so the tenant-scoped self PAT permissions can never be held
    // through it. Without that boundary a scoped device session could mint an InheritOwner
    // PAT and inherit the owner's full effective permissions.
    using var testApp = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = testApp.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    var deviceId = Guid.NewGuid();

    // The test user is the instance's first user, so it becomes a server administrator with
    // full tenant rights. The logon token derived from it must still be device-scoped.
    var user = await testApp.TestServer.Services.CreateTestUser();
    await testApp.TestServer.Services.CreateTestDevice(user.TenantId, deviceId);

    var patManager = testApp.TestServer.Services.GetRequiredService<IPersonalAccessTokenManager>();
    var patCreate = await patManager.CreateToken(
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Escalation Test PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      user.Id,
      new PrincipalDescriptor(PrincipalType.User, user.Id, user.TenantId));
    Assert.True(patCreate.IsSuccess, patCreate.Reason);

    httpClient.DefaultRequestHeaders.Add(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName, patCreate.Value.PlainTextToken);
    var logonTokenResponse = await httpClient.PostAsJsonAsync(
      HttpConstants.Internal.LogonTokensEndpoint,
      new InternalDtos.LogonTokenRequestDto(deviceId, ExpirationMinutes: 5),
      TestContext.Current.CancellationToken);
    logonTokenResponse.EnsureSuccessStatusCode();
    var logonTokenResult = await logonTokenResponse.Content.ReadFromJsonAsync<InternalDtos.LogonTokenResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(logonTokenResult);

    // Consume the logon token to establish the cookie session.
    var firstAccess = await httpClient.GetAsync(logonTokenResult.DeviceAccessUrl, TestContext.Current.CancellationToken);
    Assert.True(
      firstAccess.IsSuccessStatusCode ||
      firstAccess.StatusCode == HttpStatusCode.Redirect ||
      firstAccess.StatusCode == HttpStatusCode.Found,
      $"Expected logon token consumption to succeed, got {firstAccess.StatusCode}");

    // Drop the PAT header so subsequent requests authenticate with the logon-token cookie only.
    httpClient.DefaultRequestHeaders.Remove(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName);

    var listResponse = await httpClient.GetAsync(HttpConstants.Internal.PersonalAccessTokensEndpoint, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Forbidden, listResponse.StatusCode);

    var createResponse = await httpClient.PostAsJsonAsync(
      HttpConstants.Internal.PersonalAccessTokensEndpoint,
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Escalated PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Forbidden, createResponse.StatusCode);
  }

  [Fact]
  public async Task LogonTokenSession_CannotReachAccountManagement()
  {
    using var testApp = await TestWebServerBuilder.CreateTestServer(
      _testOutput,
      settings: new Dictionary<string, string?> { ["AppOptions:EnableInteractiveBearerLogin"] = "true" });
    using var httpClient = testApp.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    var deviceId = Guid.NewGuid();
    var user = await testApp.TestServer.Services.CreateTestUser();
    await testApp.TestServer.Services.CreateTestDevice(user.TenantId, deviceId);

    var patManager = testApp.TestServer.Services.GetRequiredService<IPersonalAccessTokenManager>();
    var patCreate = await patManager.CreateToken(
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Account Management Test PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      user.Id,
      new PrincipalDescriptor(PrincipalType.User, user.Id, user.TenantId));
    Assert.True(patCreate.IsSuccess, patCreate.Reason);

    httpClient.DefaultRequestHeaders.Add(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName, patCreate.Value.PlainTextToken);
    var logonTokenResponse = await httpClient.PostAsJsonAsync(
      HttpConstants.Internal.LogonTokensEndpoint,
      new InternalDtos.LogonTokenRequestDto(deviceId, ExpirationMinutes: 5),
      TestContext.Current.CancellationToken);
    logonTokenResponse.EnsureSuccessStatusCode();
    var logonTokenResult = await logonTokenResponse.Content.ReadFromJsonAsync<InternalDtos.LogonTokenResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(logonTokenResult);

    var firstAccess = await httpClient.GetAsync(logonTokenResult.DeviceAccessUrl, TestContext.Current.CancellationToken);
    Assert.True(firstAccess.IsSuccessStatusCode || firstAccess.StatusCode == HttpStatusCode.Redirect || firstAccess.StatusCode == HttpStatusCode.Found);

    var firstAccessContent = await firstAccess.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    Assert.Contains("Account/Logout", firstAccessContent, StringComparison.Ordinal);

    httpClient.DefaultRequestHeaders.Remove(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName);

    var managePage = await httpClient.GetAsync("/Account/Manage", TestContext.Current.CancellationToken);
    Assert.True(
      managePage.StatusCode == HttpStatusCode.Redirect ||
      managePage.StatusCode == HttpStatusCode.Found ||
      managePage.StatusCode == HttpStatusCode.Forbidden,
      $"Expected account management to be refused, got {managePage.StatusCode}");
    Assert.Contains("Account/AccessDenied", managePage.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);

    var mainPage = await httpClient.GetAsync("/", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, mainPage.StatusCode);
    var mainPageContent = await mainPage.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    Assert.Contains("This session can only access the device page.", mainPageContent, StringComparison.Ordinal);

    var manageApi = await httpClient.GetAsync($"{HttpConstants.Internal.AuthEndpoint}/manage/info", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Forbidden, manageApi.StatusCode);

    var passkeyOptions = await httpClient.PostAsync("/Account/PasskeyCreationOptions", content: null, TestContext.Current.CancellationToken);
    Assert.True(
      passkeyOptions.StatusCode == HttpStatusCode.Redirect ||
      passkeyOptions.StatusCode == HttpStatusCode.Found ||
      passkeyOptions.StatusCode == HttpStatusCode.Forbidden,
      $"Expected passkey creation to be refused, got {passkeyOptions.StatusCode}");
    Assert.Contains("Account/AccessDenied", passkeyOptions.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);

    var usersApi = await httpClient.GetAsync(HttpConstants.Internal.UsersEndpoint, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Forbidden, usersApi.StatusCode);

    var otherDeviceApi = await httpClient.GetAsync($"{HttpConstants.Internal.DevicesEndpoint}/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
    Assert.True(
      otherDeviceApi.StatusCode == HttpStatusCode.NotFound ||
      otherDeviceApi.StatusCode == HttpStatusCode.Forbidden ||
      otherDeviceApi.StatusCode == HttpStatusCode.Unauthorized,
      $"Expected another device to be hidden, got {otherDeviceApi.StatusCode}");

    using var fullSessionClient = await SignInAsync(testApp, user.Email!);
    var fullSessionManage = await fullSessionClient.GetAsync("/Account/Manage", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, fullSessionManage.StatusCode);

    var fullSessionHome = await fullSessionClient.GetStringAsync("/", TestContext.Current.CancellationToken);
    Assert.DoesNotContain("This session can only access the device page.", fullSessionHome, StringComparison.Ordinal);
  }

  [Fact]
  public async Task LogonTokenSession_CannotReachPasswordChangeRequired()
  {
    using var testApp = await TestWebServerBuilder.CreateTestServer(
      _testOutput,
      settings: new Dictionary<string, string?> { ["AppOptions:EnableInteractiveBearerLogin"] = "true" });
    using var httpClient = testApp.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    var deviceId = Guid.NewGuid();
    var user = await testApp.TestServer.Services.CreateTestUser();
    await testApp.TestServer.Services.CreateTestDevice(user.TenantId, deviceId);

    var patManager = testApp.TestServer.Services.GetRequiredService<IPersonalAccessTokenManager>();
    var patCreate = await patManager.CreateToken(
      new InternalDtos.CreatePersonalAccessTokenRequestDto("Password Change Page Test PAT", PersonalAccessTokenPermissionMode.InheritOwner),
      user.Id,
      new PrincipalDescriptor(PrincipalType.User, user.Id, user.TenantId));
    Assert.True(patCreate.IsSuccess, patCreate.Reason);

    httpClient.DefaultRequestHeaders.Add(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName, patCreate.Value.PlainTextToken);
    var logonTokenResponse = await httpClient.PostAsJsonAsync(
      HttpConstants.Internal.LogonTokensEndpoint,
      new InternalDtos.LogonTokenRequestDto(deviceId, ExpirationMinutes: 5),
      TestContext.Current.CancellationToken);
    logonTokenResponse.EnsureSuccessStatusCode();
    var logonTokenResult = await logonTokenResponse.Content.ReadFromJsonAsync<InternalDtos.LogonTokenResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(logonTokenResult);

    var firstAccess = await httpClient.GetAsync(logonTokenResult.DeviceAccessUrl, TestContext.Current.CancellationToken);
    Assert.True(firstAccess.IsSuccessStatusCode || firstAccess.StatusCode == HttpStatusCode.Redirect || firstAccess.StatusCode == HttpStatusCode.Found);

    httpClient.DefaultRequestHeaders.Remove(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName);

    using (var scope = testApp.TestServer.Services.CreateScope())
    {
      var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
      var trackedUser = await userManager.FindByIdAsync(user.Id.ToString());
      Assert.NotNull(trackedUser);
      trackedUser.RequirePasswordChange = true;
      var flagUpdate = await userManager.UpdateAsync(trackedUser);
      Assert.True(flagUpdate.Succeeded, string.Join(", ", flagUpdate.Errors.Select(error => error.Description)));
    }

    var pageResponse = await httpClient.GetAsync("/password-change-required", TestContext.Current.CancellationToken);
    Assert.True(
      pageResponse.StatusCode == HttpStatusCode.Redirect ||
      pageResponse.StatusCode == HttpStatusCode.Found ||
      pageResponse.StatusCode == HttpStatusCode.Forbidden,
      $"Expected the password change page to be refused, got {pageResponse.StatusCode}");
    Assert.Contains("Account/AccessDenied", pageResponse.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);

    using var fullSessionClient = await SignInAsync(testApp, user.Email!);
    var fullSessionPage = await fullSessionClient.GetAsync("/password-change-required", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, fullSessionPage.StatusCode);
  }

  [Fact]
  public async Task LogonTokenSession_ShouldBeRestrictedToSingleDevice()
  {
    using var testApp = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = testApp.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    var primaryDeviceId = Guid.NewGuid();
    var otherDeviceId = Guid.NewGuid();

    var user = await testApp.TestServer.Services.CreateTestUser();
    await testApp.TestServer.Services.CreateTestDevice(user.TenantId, primaryDeviceId);
    await testApp.TestServer.Services.CreateTestDevice(user.TenantId, otherDeviceId);

    var patManager = testApp.TestServer.Services.GetRequiredService<IPersonalAccessTokenManager>();
    var patCreate = await patManager.CreateToken(new InternalDtos.CreatePersonalAccessTokenRequestDto("ScopeTest PAT", PersonalAccessTokenPermissionMode.InheritOwner), user.Id, new PrincipalDescriptor(PrincipalType.User, user.Id, user.TenantId));
    Assert.True(patCreate.IsSuccess, patCreate.Reason);
    var pat = patCreate.Value.PlainTextToken;

    httpClient.DefaultRequestHeaders.Add(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName, pat);
    var logonTokenRequest = new InternalDtos.LogonTokenRequestDto(primaryDeviceId, ExpirationMinutes: 5);
    var logonTokenResponse = await httpClient.PostAsJsonAsync(HttpConstants.Internal.LogonTokensEndpoint, logonTokenRequest, cancellationToken: TestContext.Current.CancellationToken);
    logonTokenResponse.EnsureSuccessStatusCode();
    var logonTokenResult = await logonTokenResponse.Content.ReadFromJsonAsync<InternalDtos.LogonTokenResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(logonTokenResult);

    // Consume logon token (first access) to establish cookie session
    var firstAccess = await httpClient.GetAsync(logonTokenResult.DeviceAccessUrl, TestContext.Current.CancellationToken);
    Assert.True(firstAccess.IsSuccessStatusCode || firstAccess.StatusCode == HttpStatusCode.Redirect || firstAccess.StatusCode == HttpStatusCode.Found);

    // Remove PAT header so that subsequent API requests use the established cookie session
    httpClient.DefaultRequestHeaders.Remove(PersonalAccessTokenAuthenticationSchemeOptions.DefaultHeaderName);

    var primaryDeviceApi = await httpClient.GetAsync($"{HttpConstants.Internal.DevicesEndpoint}/{primaryDeviceId}", TestContext.Current.CancellationToken);
    Assert.True(primaryDeviceApi.IsSuccessStatusCode, $"Expected success for primary device, got {primaryDeviceApi.StatusCode}");

    // Attempt to access other device API (should be hidden as not found due to DeviceSessionScope restriction)
    var otherDeviceApi = await httpClient.GetAsync($"{HttpConstants.Internal.DevicesEndpoint}/{otherDeviceId}", TestContext.Current.CancellationToken);
    Assert.True(
      otherDeviceApi.StatusCode == HttpStatusCode.NotFound ||
      otherDeviceApi.StatusCode == HttpStatusCode.Forbidden ||
      otherDeviceApi.StatusCode == HttpStatusCode.Unauthorized,
      $"Expected NotFound/Forbidden/Unauthorized for other device, got {otherDeviceApi.StatusCode}");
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
