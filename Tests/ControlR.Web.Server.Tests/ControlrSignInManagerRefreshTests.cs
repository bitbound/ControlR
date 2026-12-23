using System.Security.Claims;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Pins the no-op guard in ControlrSignInManager.RefreshSignInAsync. A few account pages, such as
/// ConfirmEmailChange, refresh the session without the full-session policy, so the guard is the
/// only thing keeping a credential cookie from being rebuilt with the owner's full claims.
/// </summary>
public class ControlrSignInManagerRefreshTests(ITestOutputHelper output)
{
  [Fact]
  public async Task RefreshSignInAsync_WhenSessionCarriesCredentialId_LeavesCookieUntouched()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(output);
    var user = await testServer.Services.CreateTestUser();

    var cookie = await IssueCookieAsync(
      testServer,
      user,
      new Claim(PrincipalClaimTypes.CredentialId, Guid.NewGuid().ToString()));

    var reissuedCookies = await RefreshAndCollectCookiesAsync(testServer, user, cookie);

    Assert.Empty(reissuedCookies);
  }

  [Fact]
  public async Task RefreshSignInAsync_WhenSessionHasNoCredentialId_ReissuesCookie()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(output);
    var user = await testServer.Services.CreateTestUser();

    var cookie = await IssueCookieAsync(testServer, user);

    var reissuedCookies = await RefreshAndCollectCookiesAsync(testServer, user, cookie);

    Assert.Contains(".AspNetCore.Identity.Application", reissuedCookies.Select(pair => pair.Split('=')[0]));
  }

  private static async Task<string> IssueCookieAsync(TestWebServer testServer, AppUser user, params Claim[] additionalClaims)
  {
    using var scope = testServer.Services.CreateScope();
    var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;

    var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>();
    await signInManager.SignInWithClaimsAsync(user, authenticationProperties: null, additionalClaims);

    var applicationCookie = httpContext.Response.Headers.SetCookie
      .Select(value => value?.Split(';')[0])
      .FirstOrDefault(value => value?.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal) == true);

    Assert.NotNull(applicationCookie);
    return applicationCookie!;
  }

  private static async Task<string[]> RefreshAndCollectCookiesAsync(TestWebServer testServer, AppUser user, string cookieHeader)
  {
    using var scope = testServer.Services.CreateScope();
    var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    httpContext.Request.Headers.Cookie = cookieHeader;
    scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;

    var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>();
    await signInManager.RefreshSignInAsync(user);

    return [.. httpContext.Response.Headers.SetCookie.Select(value => value ?? string.Empty)];
  }
}
