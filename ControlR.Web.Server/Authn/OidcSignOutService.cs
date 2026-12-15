using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;

namespace ControlR.Web.Server.Authn;

/// <summary>
/// Builds the authority's end-session URL, so signing out ends the provider session as well as the
/// ControlR cookie.
/// </summary>
public interface IOidcSignOutService
{
  /// <summary>
  /// Builds the URL that ends the provider session the supplied id_token belongs to.
  /// </summary>
  /// <returns>
  /// The end-session URL, or <see langword="null"/> when there is no provider session to end or the
  /// authority cannot be reached. Sign-out then stays local and says so in the log.
  /// </returns>
  Task<string?> TryGetEndSessionUrlAsync(string? idToken, CancellationToken cancellationToken);
}

/// <inheritdoc />
internal sealed class OidcSignOutService(
  IOptionsMonitor<OpenIdConnectOptions> openIdConnectOptions,
  IOptionsMonitor<OidcOptions> oidcOptions,
  ILogger<OidcSignOutService> logger) : IOidcSignOutService
{
  internal const string IdTokenName = "id_token";

  public async Task<string?> TryGetEndSessionUrlAsync(string? idToken, CancellationToken cancellationToken)
  {
    if (!oidcOptions.CurrentValue.EnableRpInitiatedLogout)
    {
      return null;
    }

    // A sign-in that never went through the authority has no provider session to end.
    if (string.IsNullOrWhiteSpace(idToken))
    {
      return null;
    }

    var configurationManager = openIdConnectOptions.Get(OpenIdConnectRegistration.Scheme).ConfigurationManager;
    if (configurationManager is null)
    {
      logger.LogWarning(
        "Sign-out could not end the provider session because no single sign-on authority is configured.");
      return null;
    }

    try
    {
      var configuration = await configurationManager.GetConfigurationAsync(cancellationToken);
      if (string.IsNullOrWhiteSpace(configuration.EndSessionEndpoint))
      {
        logger.LogWarning(
          "Sign-out could not end the provider session because the authority publishes no end-session endpoint.");
        return null;
      }

      return QueryHelpers.AddQueryString(configuration.EndSessionEndpoint, "id_token_hint", idToken);
    }
    catch (Exception ex)
    {
      logger.LogWarning(
        ex,
        "Sign-out could not end the provider session because the authority's configuration could not be read.");
      return null;
    }
  }
}
