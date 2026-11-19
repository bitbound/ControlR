using ControlR.Libraries.TestingUtilities.Logging;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Startup is the only place an operator learns that single sign-on is configured but inert, so each
/// refusal has to name the option that caused it.
/// </summary>
public sealed class OidcConfigurationWarningTests
{
  [Fact]
  public void LogOidcConfigurationWarnings_WithLocalAuthDisabledAndNoProvider_WarnsNoSignInRemains()
  {
    var logs = RunWarnings(CreateOptions(
      authority: null,
      clientId: null,
      clientSecret: null,
      disableLocalAuth: true));

    var warning = Assert.Single(logs);
    Assert.Contains("no interactive sign-in method remains", warning.Message);

    Assert.Empty(RunWarnings(CreateOptions(disableLocalAuth: true)));
  }

  [Fact]
  public void LogOidcConfigurationWarnings_WithNoOidcOptions_LogsNothing()
  {
    var logs = RunWarnings(new AppOptions());

    Assert.Empty(logs);
  }

  [Fact]
  public void LogOidcConfigurationWarnings_WithPartialOptions_NamesTheMissingOnes()
  {
    var logs = RunWarnings(CreateOptions(clientSecret: null));

    var warning = Assert.Single(logs);
    Assert.Equal(LogLevel.Warning, warning.LogLevel);
    Assert.Contains("configuration is incomplete", warning.Message);
    Assert.Contains("OidcClientSecret set: False", warning.Message);
  }

  [Fact]
  public void LogOidcConfigurationWarnings_WithPlainHttpAuthority_WarnsOnlyWhenHttpsIsRelaxed()
  {
    var relaxed = RunWarnings(CreateOptions(
      authority: "http://keycloak.lan/realms/controlr",
      requireHttpsMetadata: false));
    Assert.Contains(relaxed, x => x.Message.Contains("plain HTTP authority"));

    Assert.Empty(RunWarnings(CreateOptions()));
  }

  [Fact]
  public void LogOidcConfigurationWarnings_WithPublicRegistrationOff_WarnsNewAccountsAreRefused()
  {
    var logs = RunWarnings(CreateOptions(enablePublicRegistration: false));

    var warning = Assert.Single(logs);
    Assert.Contains("EnablePublicRegistration is false", warning.Message);
  }

  [Fact]
  public void LogOidcConfigurationWarnings_WithUnusableAuthority_ReportsSsoDisabled()
  {
    var logs = RunWarnings(CreateOptions(authority: "keycloak.example.com/realms/controlr"));

    var warning = Assert.Single(logs);
    Assert.Contains("is not an absolute https URI", warning.Message);
  }

  private static AppOptions CreateOptions(
    string? authority = "https://idp.example.com/realms/controlr",
    string? clientId = "controlr-client",
    string? clientSecret = "s3cret",
    bool requireHttpsMetadata = true,
    bool enablePublicRegistration = true,
    bool disableLocalAuth = false) =>
    new()
    {
      OidcAuthority = authority,
      OidcClientId = clientId,
      OidcClientSecret = clientSecret,
      OidcRequireHttpsMetadata = requireHttpsMetadata,
      EnablePublicRegistration = enablePublicRegistration,
      DisableLocalAuth = disableLocalAuth,
    };

  private static IReadOnlyList<CapturedLog> RunWarnings(AppOptions appOptions)
  {
    var provider = new CapturingLoggerProvider();
    var builder = Host.CreateEmptyApplicationBuilder(null);
    builder.Services.AddSingleton<IOptions<AppOptions>>(new OptionsWrapper<AppOptions>(appOptions));
    builder.Logging.AddProvider(provider);

    using var host = builder.Build();
    host.LogOidcConfigurationWarnings();

    return provider.Logs;
  }
}
