using ControlR.Web.Server.Authn;

namespace ControlR.Web.Server.Services;

// Runtime SSO state for DI consumers. Startup code reads OidcConfigurationRules directly
// because it runs before the container exists.
public interface ISsoStatusProvider
{
  bool IsEnabled { get; }
}

internal class SsoStatusProvider(IOptionsMonitor<OidcOptions> oidcOptions) : ISsoStatusProvider
{
  public bool IsEnabled => OidcConfigurationRules.IsConfigured(oidcOptions.CurrentValue);
}
