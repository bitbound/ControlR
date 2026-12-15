using System.Text.RegularExpressions;
using ControlR.Web.Server.Tests.Helpers;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Every configured provider is one button in one style. A provider that gets its own artwork or its
/// own brand icon makes the login page read as a set of special cases, and the instance that adds a
/// fourth provider gets a fourth look.
/// </summary>
public class ExternalLoginPickerPresentationTests(ITestOutputHelper output)
{
  private static readonly Regex _pickerFormRegex = new(
    @"<form[^>]*action=""Account/PerformExternalLogin""[^>]*>(?<body>[\s\S]*?)</form>",
    RegexOptions.IgnoreCase | RegexOptions.Compiled);

  private static readonly Regex _buttonRegex = new(
    @"<button[\s\S]*?</button>",
    RegexOptions.IgnoreCase | RegexOptions.Compiled);

  [Fact]
  public async Task Login_RendersEveryProviderWithTheSameButton()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(
      output,
      settings: new Dictionary<string, string?>
      {
        ["Oidc:Authority"] = "https://idp.example.com/realms/controlr",
        ["Oidc:ClientId"] = "controlr-client",
        ["Oidc:ClientSecret"] = "s3cret",
        ["Oidc:DisplayName"] = "Corporate SSO",
        ["AppOptions:MicrosoftClientId"] = "microsoft-client",
        ["AppOptions:MicrosoftClientSecret"] = "microsoft-secret",
        ["AppOptions:GitHubClientId"] = "github-client",
        ["AppOptions:GitHubClientSecret"] = "github-secret",
        ["AppOptions:DisableEmailSending"] = "true",
      });

    using var httpClient = await testServer.GetHttpClient();
    var page = await httpClient.GetStringAsync("/Account/Login", TestContext.Current.CancellationToken);

    var buttons = _pickerFormRegex.Matches(page)
      .Select(form => _buttonRegex.Match(form.Groups["body"].Value).Value)
      .Where(button => !string.IsNullOrEmpty(button))
      .ToArray();

    Assert.Multiple(
      () => Assert.Equal(3, buttons.Length),
      () => Assert.DoesNotContain("sign-in-microsoft.svg", page, StringComparison.Ordinal));

    // The provider name is the only text that may differ between the three buttons.
    var normalized = buttons
      .Select(button => button
        .Replace("Microsoft", string.Empty, StringComparison.Ordinal)
        .Replace("GitHub", string.Empty, StringComparison.Ordinal)
        .Replace("Corporate SSO", string.Empty, StringComparison.Ordinal))
      .ToArray();

    Assert.All(normalized, button => Assert.Equal(normalized[0], button));
  }
}
