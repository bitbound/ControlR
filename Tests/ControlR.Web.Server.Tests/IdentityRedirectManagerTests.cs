using ControlR.Web.Server.Components.Account;
using Microsoft.AspNetCore.Components;

namespace ControlR.Web.Server.Tests;

// The guard is only worth what its attack string is worth, so these drive the real
// IdentityRedirectManager and assert the target it hands to navigation. Recording at NavigateToCore
// keeps the assertion about the guard rather than about which NavigationManager the app runs under.
public class IdentityRedirectManagerTests
{

  // An absolute same-origin URL whose path starts with a slash spelling. ToBaseRelativePath strips
  // the base address including its trailing slash, which can leave whitespace or a control character
  // in front, and Uri resolution drops those before reading the URL.
  [Theory]
  [InlineData("https://controlr.example.com/ //evil.example/x", "/evil.example/x")]
  [InlineData("https://controlr.example.com/\t//evil.example/x", "/evil.example/x")]
  [InlineData("https://controlr.example.com/\tAccount/Login", "Account/Login")]
  public void RedirectTo_WhenStrippingTheBaseLeavesAnIgnorablePrefix_HandsOverALocalPath(
    string returnUrl,
    string expected)
  {
    var navigation = new RecordingNavigationManager();
    var redirectManager = new IdentityRedirectManager(navigation);

    redirectManager.RedirectTo(returnUrl);

    Assert.Equal(expected, navigation.NavigatedTo);
  }

  [Theory]
  [InlineData("//evil.example/x")]
  [InlineData("/\\evil.example/x")]
  [InlineData("\\evil.example/x")]
  [InlineData("////evil.example/x")]
  [InlineData("https://controlr.example.com///evil.example/x")]
  [InlineData("https://controlr.example.com/\\evil.example/x")]
  [InlineData("https://evil.example/x")]
  [InlineData("\\\\evil.example\\x")]
  public void RedirectTo_WhenTargetIsOffOrigin_HandsOverALocalPath(string returnUrl)
  {
    var navigation = new RecordingNavigationManager();
    var redirectManager = new IdentityRedirectManager(navigation);

    redirectManager.RedirectTo(returnUrl);

    Assert.NotNull(navigation.NavigatedTo);
    var target = new Uri(navigation.NavigatedTo, UriKind.RelativeOrAbsolute);
    if (target.IsAbsoluteUri)
    {
      Assert.Equal("controlr.example.com", target.Host);
    }
    else
    {
      // A protocol-relative value is the one spelling that leaves the site once navigation resolves it
      // against the base address.
      Assert.False(navigation.NavigatedTo.StartsWith("//", StringComparison.Ordinal));
    }
  }

  [Theory]
  [InlineData("/Account/ConfirmAccount", "/Account/ConfirmAccount")]
  [InlineData("/Account/Register?tenantId=1", "/Account/Register?tenantId=1")]
  [InlineData("https://controlr.example.com/Account/Login", "Account/Login")]
  public void RedirectTo_WhenTargetIsThisApp_HandsOverThatTarget(string returnUrl, string expected)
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
