using ControlR.Web.Server.Services;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControlR.Web.Server.Tests;

// The flag and the scheme come from one snapshot of the same options object. Registering the flag as a
// live reader, or registering it from a different read than the scheme, makes them disagree after a
// config reload, and nothing else in the suite notices.
public class SsoStatusRegistrationGuardTests
{
  [Fact]
  public async Task ServerRegistrations_WhenOidcFullyConfigured_ReportsEnabledAndRegistersScheme()
  {
    var (status, schemes) = await GetSsoState(new Dictionary<string, string?>
    {
      ["Oidc:Authority"] = "https://idp.example.com/realms/controlr",
      ["Oidc:ClientId"] = "controlr",
      ["Oidc:ClientSecret"] = "secret",
    });

    Assert.NotNull(status);
    Assert.True(status.IsEnabled);
    Assert.Contains(OpenIdConnectRegistration.Scheme, schemes);
  }

  [Fact]
  public async Task ServerRegistrations_WhenOidcMissingSecret_ReportsDisabledAndRegistersNoScheme()
  {
    var (status, schemes) = await GetSsoState(new Dictionary<string, string?>
    {
      ["Oidc:Authority"] = "https://idp.example.com/realms/controlr",
      ["Oidc:ClientId"] = "controlr",
    });

    Assert.NotNull(status);
    Assert.False(status.IsEnabled);
    Assert.DoesNotContain(OpenIdConnectRegistration.Scheme, schemes);
  }

  // Resolving the provider is only used to read the frozen instance and the scheme list, so no request
  // pipeline and no database is involved.
  private static async Task<(ISsoStatusProvider? Status, IReadOnlyList<string> Schemes)> GetSsoState(
    Dictionary<string, string?> oidcSettings)
  {
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
      EnvironmentName = "Testing",
    });

    var settings = new Dictionary<string, string?>
    {
      ["AppOptions:UseInMemoryDatabase"] = "true",
      ["AppOptions:InMemoryDatabaseName"] = $"sso-status-guard-{Guid.NewGuid():N}",
    };
    foreach (var (key, value) in oidcSettings)
    {
      settings[key] = value;
    }

    _ = builder.Configuration.AddInMemoryCollection(settings);
    _ = await builder.AddControlrServer(false);

    var statusDescriptor = builder.Services.Single(x => x.ServiceType == typeof(ISsoStatusProvider));

    // A frozen value arrives as an instance. A type or factory registration could read configuration
    // again at resolve time, which is the drift this pins out.
    Assert.Equal(ServiceLifetime.Singleton, statusDescriptor.Lifetime);
    Assert.NotNull(statusDescriptor.ImplementationInstance);

    await using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions
    {
      ValidateScopes = false,
      ValidateOnBuild = false,
    });

    var status = provider.GetService<ISsoStatusProvider>();
    var schemes = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value.Schemes
      .Select(x => x.Name)
      .ToList();

    return (status, schemes);
  }
}
