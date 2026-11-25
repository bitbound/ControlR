using ControlR.Web.Server.Startup;

namespace ControlR.Web.Server.Services;

// Runtime SSO state for DI consumers. Startup code reads OpenIdConnectRegistration directly
// because it runs before the container exists.
public interface ISsoStatusProvider
{
  bool IsEnabled { get; }
}

internal class SsoStatusProvider(IOptionsMonitor<OidcOptions> oidcOptions) : ISsoStatusProvider
{
  public bool IsEnabled => OpenIdConnectRegistration.IsConfigured(oidcOptions.CurrentValue);
}
