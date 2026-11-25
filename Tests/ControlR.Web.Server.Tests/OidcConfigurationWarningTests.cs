using ControlR.Libraries.TestingUtilities.Logging;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Startup;
using Microsoft.EntityFrameworkCore;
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
  public async Task LogOidcConfigurationWarnings_WithBootstrapStillEnabled_DoesNotWarnNoInteractivePath()
  {
    var logs = await RunWarnings(CreateOptions(
      disableLocalAuth: true,
      disableFirstUserSelfRegistration: false,
      enablePublicRegistration: false));

    Assert.DoesNotContain(logs, x => x.Message.Contains("no interactive sign-in path"));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithLocalAuthAndBootstrapDisabledAndNoProvider_WarnsNoInteractivePath()
  {
    var logs = await RunWarnings(CreateOptions(
      authority: null,
      clientId: null,
      clientSecret: null,
      disableLocalAuth: true,
      disableFirstUserSelfRegistration: true,
      enablePublicRegistration: false));

    Assert.Contains(logs, x => x.Message.Contains("no interactive sign-in path"));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithLocalAuthAndBootstrapDisabledButUsersExist_DoesNotWarnNoInteractivePath()
  {
    var logs = await RunWarnings(CreateOptions(
      disableLocalAuth: true,
      disableFirstUserSelfRegistration: true,
      enablePublicRegistration: false), seedUser: true);

    Assert.DoesNotContain(logs, x => x.Message.Contains("no interactive sign-in path"));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithLocalAuthDisabledAndNoProvider_WarnsLocalSignInIsRefused()
  {
    var logs = await RunWarnings(CreateOptions(
      authority: null,
      clientId: null,
      clientSecret: null,
      disableLocalAuth: true));

    var warning = Assert.Single(logs);
    Assert.Contains("local sign-in is refused", warning.Message);

    Assert.Empty(await RunWarnings(CreateOptions(disableLocalAuth: true)));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithNoOidcOptions_LogsNothing()
  {
    var logs = await RunWarnings(new Fixture(new AppOptions(), new OidcOptions()));

    Assert.Empty(logs);
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithPartialOptions_NamesTheMissingOnes()
  {
    var logs = await RunWarnings(CreateOptions(clientSecret: null));

    var warning = Assert.Single(logs);
    Assert.Equal(LogLevel.Warning, warning.LogLevel);
    Assert.Contains("configuration is incomplete", warning.Message);
    Assert.Contains("Oidc:ClientSecret set: False", warning.Message);
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithPlainHttpAuthority_WarnsOnlyWhenHttpsIsRelaxed()
  {
    var relaxed = await RunWarnings(CreateOptions(
      authority: "http://keycloak.lan/realms/controlr",
      requireHttpsMetadata: false));
    Assert.Contains(relaxed, x => x.Message.Contains("plain HTTP authority"));

    Assert.Empty(await RunWarnings(CreateOptions()));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithPublicRegistrationAndSso_Throws()
  {
    // Public registration and single sign-on are mutually exclusive, so enabling both fails at
    // startup rather than leaving a conflicting instance running.
    await Assert.ThrowsAsync<InvalidOperationException>(() => RunWarnings(CreateOptions(enablePublicRegistration: true)));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithSsoConfigured_DoesNotWarnNoInteractivePath()
  {
    // A configured provider signs identities in and creates their accounts even with public
    // registration off, so it is an interactive path while the first-user bootstrap is disabled.
    var logs = await RunWarnings(CreateOptions(
      disableLocalAuth: true,
      disableFirstUserSelfRegistration: true,
      enablePublicRegistration: false));

    Assert.DoesNotContain(logs, x => x.Message.Contains("no interactive sign-in path"));
  }

  [Fact]
  public async Task LogOidcConfigurationWarnings_WithUnusableAuthority_ReportsSsoDisabled()
  {
    var logs = await RunWarnings(CreateOptions(authority: "keycloak.example.com/realms/controlr"));

    var warning = Assert.Single(logs);
    Assert.Contains("is not an absolute https URI", warning.Message);
  }

  private static Fixture CreateOptions(
    string? authority = "https://idp.example.com/realms/controlr",
    string? clientId = "controlr-client",
    string? clientSecret = "s3cret",
    bool requireHttpsMetadata = true,
    bool enablePublicRegistration = false,
    bool disableLocalAuth = false,
    bool disableFirstUserSelfRegistration = false) =>
    new(
      new AppOptions
      {
        EnablePublicRegistration = enablePublicRegistration,
        DisableLocalAuth = disableLocalAuth,
        DisableFirstUserSelfRegistration = disableFirstUserSelfRegistration,
      },
      new OidcOptions
      {
        Authority = authority,
        ClientId = clientId,
        ClientSecret = clientSecret,
        RequireHttpsMetadata = requireHttpsMetadata,
      });

  private static async Task<IReadOnlyList<CapturedLog>> RunWarnings(Fixture fixture, bool seedUser = false)
  {
    var provider = new CapturingLoggerProvider();
    var builder = Host.CreateEmptyApplicationBuilder(null);
    builder.Services.AddSingleton<IOptions<AppOptions>>(new OptionsWrapper<AppOptions>(fixture.App));
    builder.Services.AddSingleton<IOptions<OidcOptions>>(new OptionsWrapper<OidcOptions>(fixture.Oidc));
    builder.Services.AddDbContextFactory<AppDb>(options => options.UseInMemoryDatabase($"oidc-warnings-{Guid.NewGuid()}"));
    builder.Logging.AddProvider(provider);

    using var host = builder.Build();

    if (seedUser)
    {
      await using var scope = host.Services.CreateAsyncScope();
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Seed Tenant" };
      db.Tenants.Add(tenant);
      db.Users.Add(new AppUser
      {
        Id = Guid.NewGuid(),
        UserName = "seed@test.local",
        Email = "seed@test.local",
        TenantId = tenant.Id,
      });
      await db.SaveChangesAsync();
    }

    await host.LogOidcConfigurationWarnings();

    return provider.Logs;
  }

  // The startup warnings read the app flags and the provider settings from two objects, so the
  // fixture builds both together and each test names only what it varies.
  private sealed record Fixture(AppOptions App, OidcOptions Oidc);
}