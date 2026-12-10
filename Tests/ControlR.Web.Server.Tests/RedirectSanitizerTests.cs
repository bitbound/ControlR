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
  public void StripUnsafeLeadingSlashes_WhenAlreadySameOrigin_ReturnsInputUnchanged(string input)
  {
    Assert.Equal(input, RedirectSanitizer.StripUnsafeLeadingSlashes(input));
  }

  [Theory]
  [InlineData("//evil.example/x", "/evil.example/x")]
  [InlineData("//evil.example", "/evil.example")]
  [InlineData("/\\evil.example/x", "/evil.example/x")]
  [InlineData("\\evil.example/x", "/evil.example/x")]
  [InlineData("\\/evil.example/x", "/evil.example/x")]
  [InlineData("////evil.example/x", "/evil.example/x")]
  // Browsers and Uri resolution drop these before reading the URL, so they can hide a slash spelling.
  [InlineData(" //evil.example/x", "/evil.example/x")]
  [InlineData("\t//evil.example/x", "/evil.example/x")]
  [InlineData("\r\n//evil.example/x", "/evil.example/x")]
  [InlineData(" \t//evil.example/x", "/evil.example/x")]
  public void StripUnsafeLeadingSlashes_WhenPrefixedWithSlashSpelling_StripsToSingleLocalSlash(
    string input,
    string expected)
  {
    Assert.Equal(expected, RedirectSanitizer.StripUnsafeLeadingSlashes(input));
  }
}
