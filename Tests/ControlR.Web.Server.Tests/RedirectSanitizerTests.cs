using ControlR.Web.Server.Authn;

namespace ControlR.Web.Server.Tests;

public class RedirectSanitizerTests
{

  // Tripwire on the framework behavior the caller's second guard depends on. It tests no production
  // code, and it fails if a .NET change ever lets a backslash host look like a relative path.
  [Fact]
  public void IsWellFormedUriString_WhenBackslashProtocolRelative_IsFalse()
  {
    Assert.False(Uri.IsWellFormedUriString(@"\\evil.example\x", UriKind.Relative));
  }

  [Theory]
  [InlineData("")]
  [InlineData("/")]
  [InlineData("/Account/ConfirmAccount")]
  [InlineData("/Account/Register?tenantId=1")]
  [InlineData("?returnUrl=/Account/Login")]
  public void StripProtocolRelativePrefix_WhenAlreadySameOrigin_ReturnsInputUnchanged(string input)
  {
    Assert.Equal(input, RedirectSanitizer.StripProtocolRelativePrefix(input));
  }

  // A single leading backslash has no authority either, so it is left alone. IdentityRedirectManager
  // still applies its own relative-URI check, and LocalRedirect refuses anything with an authority.
  [Theory]
  [InlineData("\\evil.example/x")]
  [InlineData("\\/evil.example/x")]
  public void StripProtocolRelativePrefix_WhenBackslashPrefixed_ReturnsInputUnchanged(string input)
  {
    Assert.Equal(input, RedirectSanitizer.StripProtocolRelativePrefix(input));
  }

  [Theory]
  [InlineData("//evil.example/x", "/evil.example/x")]
  [InlineData("//evil.example", "/evil.example")]
  [InlineData("/\\evil.example/x", "/evil.example/x")]
  [InlineData("////evil.example/x", "/evil.example/x")]
  public void StripProtocolRelativePrefix_WhenProtocolRelative_StripsHostToSingleSlash(
    string input,
    string expected)
  {
    Assert.Equal(expected, RedirectSanitizer.StripProtocolRelativePrefix(input));
  }
}
