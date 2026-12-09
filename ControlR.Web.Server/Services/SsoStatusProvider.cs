namespace ControlR.Web.Server.Services;

// Runtime SSO state for DI consumers. Startup code reads OidcConfigurationRules directly
// because it runs before the container exists.
public interface ISsoStatusProvider
{
  bool IsEnabled { get; }
}

// The flag is frozen at startup on purpose. The OIDC scheme itself is registered once from the same
// configuration snapshot, so reporting a live value here would say single sign-on moved while the
// provider still runs under the rules it started with.
internal class SsoStatusProvider(bool isEnabled) : ISsoStatusProvider
{
  public bool IsEnabled => isEnabled;
}
