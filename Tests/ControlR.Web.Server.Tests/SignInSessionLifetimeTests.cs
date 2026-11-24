using ControlR.Web.Server.Options;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// A sign-in that renews itself on activity never repeats whatever admitted it, so a decision the
/// identity provider makes about an account stays unenforced for as long as somebody keeps the tab
/// open. The configured lifetime has to reach the application cookie, and renewal has to stay off.
/// </summary>
public class SignInSessionLifetimeTests(ITestOutputHelper output)
{
  [Fact]
  public async Task ApplicationCookie_WithConfiguredHours_HasThatFixedLifetime()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      output,
      extraConfiguration: new Dictionary<string, string?>
      {
        ["AppOptions:SignInSessionExpirationHours"] = "3",
      });

    var options = GetApplicationCookieOptions(testApp.Services);

    Assert.Equal(TimeSpan.FromHours(3), options.ExpireTimeSpan);
    Assert.False(options.SlidingExpiration);
  }

  [Fact]
  public async Task ApplicationCookie_WithNoConfiguration_HasTheDefaultFixedLifetime()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(output);

    var options = GetApplicationCookieOptions(testApp.Services);

    Assert.Equal(
      TimeSpan.FromHours(AppOptions.DefaultSignInSessionExpirationHours),
      options.ExpireTimeSpan);
    Assert.False(options.SlidingExpiration);
  }

  private static CookieAuthenticationOptions GetApplicationCookieOptions(IServiceProvider services) =>
    services
      .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
      .Get(IdentityConstants.ApplicationScheme);
}
