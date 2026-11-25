using ControlR.Web.Client.Services;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Pins that the public base URL surfaced in <c>PublicServerSettings</c> comes from the configured
/// <c>AppOptions:PublicBaseUrl</c> through <c>IPublicUrlProvider</c>, and stays null when unset.
/// </summary>
public class PublicServerSettingsProviderServerTests(ITestOutputHelper testOutput)
{
  [Fact]
  public async Task GetPublicServerSettings_WhenLocalAuthDisabled_KeepsPublicRegistrationButHidesLocalRegistration()
  {
    // On an empty SSO-only instance the first-user bootstrap still reports registration open so an
    // external identity can onboard, but the local Register affordance must agree with the refusal.
    await using var testApp = await TestAppBuilder.CreateTestApp(
      testOutput,
      extraConfiguration: new Dictionary<string, string?> { ["AppOptions:DisableLocalAuth"] = "true" });

    using var scope = testApp.CreateScope();
    var provider = scope.ServiceProvider.GetRequiredService<IPublicServerSettingsProvider>();

    var settings = await provider.GetPublicServerSettings();

    Assert.True(settings.IsPublicRegistrationEnabled);
    Assert.False(settings.IsLocalRegistrationEnabled);
  }

  [Fact]
  public async Task GetPublicServerSettings_WhenLocalAuthEnabled_EnablesLocalRegistration()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput);

    using var scope = testApp.CreateScope();
    var provider = scope.ServiceProvider.GetRequiredService<IPublicServerSettingsProvider>();

    var settings = await provider.GetPublicServerSettings();

    Assert.True(settings.IsPublicRegistrationEnabled);
    Assert.True(settings.IsLocalRegistrationEnabled);
  }

  [Fact]
  public async Task GetPublicServerSettings_WhenPublicBaseUrlConfigured_PopulatesPublicBaseUrl()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      testOutput,
      extraConfiguration: new Dictionary<string, string?> { ["AppOptions:PublicBaseUrl"] = "https://controlr.test" });

    using var scope = testApp.CreateScope();
    var provider = scope.ServiceProvider.GetRequiredService<IPublicServerSettingsProvider>();

    var settings = await provider.GetPublicServerSettings();

    Assert.Equal("https://controlr.test", settings.PublicBaseUrl);
  }

  [Fact]
  public async Task GetPublicServerSettings_WhenPublicBaseUrlNotConfigured_LeavesPublicBaseUrlNull()
  {
    // appsettings.Testing.json, which the harness loads, sets a usable PublicBaseUrl. Simulating an
    // install that never configured one requires overriding it with the empty string.
    await using var testApp = await TestAppBuilder.CreateTestApp(
      testOutput,
      extraConfiguration: new Dictionary<string, string?> { ["AppOptions:PublicBaseUrl"] = "" });

    using var scope = testApp.CreateScope();
    var provider = scope.ServiceProvider.GetRequiredService<IPublicServerSettingsProvider>();

    var settings = await provider.GetPublicServerSettings();

    Assert.Null(settings.PublicBaseUrl);
  }

  [Fact]
  public async Task GetPublicServerSettings_WhenSsoConfigured_ReportsSsoEnabled()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      testOutput,
      extraConfiguration: new Dictionary<string, string?>
      {
        ["Oidc:Authority"] = "https://idp.example.com/realms/controlr",
        ["Oidc:ClientId"] = "controlr-client",
        ["Oidc:ClientSecret"] = "s3cret",
      });

    using var scope = testApp.CreateScope();
    var provider = scope.ServiceProvider.GetRequiredService<IPublicServerSettingsProvider>();

    var settings = await provider.GetPublicServerSettings();

    Assert.True(settings.IsSsoEnabled);
  }
}
