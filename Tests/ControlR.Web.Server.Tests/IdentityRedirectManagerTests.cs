using ControlR.Web.Server.Components.Account;
using Microsoft.AspNetCore.Components;

namespace ControlR.Web.Server.Tests;

// The template guard resolves the target to an absolute URI and only accepts it while it stays
// within the app; anything else sends navigation to the app root. These rows drive the real
// IdentityRedirectManager and assert the target handed to NavigateToCore, so the assertion is
// about the guard rather than about which NavigationManager the app runs under.
public class IdentityRedirectManagerTests
{

  // The spellings that escaped or shaped the earlier ToBaseRelativePath guard, plus userinfo and
  // embedded-tab hosts. Whatever the parser does with each, the one thing navigation may never
  // receive is an authority other than the app's own.
  [Theory]
  [InlineData("//evil.example/x")]
  [InlineData(" //evil.example/x")]
  [InlineData("\t//evil.example/x")]
  [InlineData("\\\\evil.example\\x")]
  [InlineData("\\evil.example/x")]
  [InlineData("/\\evil.example/x")]
  [InlineData("https://evil.example/x")]
  [InlineData("https://controlr.example.com///evil.example/x")]
  [InlineData("https://controlr.example.com/\\evil.example/x")]
  [InlineData("https://controlr.example.com/ //evil.example/x")]
  [InlineData("https://controlr.example.com/\tAccount/Login")]
  [InlineData("https://evil@controlr.example.com/x")]
  [InlineData("https://controlr.example.com@evil.example/x")]
  [InlineData("https://ev\til.example/x")]
  public void RedirectTo_WhenTargetCouldLeaveTheApp_StaysOnTheAppsOwnHost(string returnUrl)
  {
    var navigation = new RecordingNavigationManager();
    var redirectManager = new IdentityRedirectManager(navigation);

    redirectManager.RedirectTo(returnUrl);

    Assert.NotNull(navigation.NavigatedTo);
    var resolved = new Uri(navigation.NavigatedTo, UriKind.RelativeOrAbsolute);
    Assert.True(resolved.IsAbsoluteUri, $"Expected an absolute target, got '{navigation.NavigatedTo}'.");
    Assert.Equal("controlr.example.com", resolved.Host);
  }

  [Theory]
  [InlineData("/Account/Login", "https://controlr.example.com/Account/Login")]
  [InlineData("Account/Login", "https://controlr.example.com/Account/Login")]
  [InlineData("/Account/Register?tenantId=1", "https://controlr.example.com/Account/Register?tenantId=1")]
  [InlineData("https://controlr.example.com/Account/Login", "https://controlr.example.com/Account/Login")]
  public void RedirectTo_WhenTargetIsWithinTheApp_NavigatesToTheResolvedTarget(
    string returnUrl,
    string expected)
  {
    var navigation = new RecordingNavigationManager();
    var redirectManager = new IdentityRedirectManager(navigation);

    redirectManager.RedirectTo(returnUrl);

    Assert.Equal(expected, navigation.NavigatedTo);
  }

  private sealed class RecordingNavigationManager : NavigationManager
  {
    public RecordingNavigationManager() => Initialize("https://controlr.example.com/", "https://controlr.example.com/");

    public string? NavigatedTo { get; private set; }

    protected override void NavigateToCore(string uri, bool forceLoad) => NavigatedTo = uri;
  }
}
