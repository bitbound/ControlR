using ControlR.Web.Server.Authn;

namespace ControlR.Web.Server.Tests;

public class RedirectSanitizerTests
{

  // The caller in IdentityRedirectManager drops any value that is not a well-formed relative URI.
  // This holds the premise that a backslash host cannot arrive at the sanitizer already escaped.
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

  // The guard is what the sanitizer exists to defend, so the sanitizer's own output must clear it.
  [Theory]
  [InlineData("//evil.example/x")]
  [InlineData("/\\evil.example/x")]
  public void StripProtocolRelativePrefix_WhenProtocolRelative_OutputPassesCallerRelativeCheck(string input)
  {
    Assert.True(
      Uri.IsWellFormedUriString(RedirectSanitizer.StripProtocolRelativePrefix(input), UriKind.Relative));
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
