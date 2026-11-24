using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;
using ControlR.Web.Client.Services;
using ControlR.Web.Server.Startup;

namespace ControlR.Web.Server.Services.Users;

internal class PublicServerSettingsProviderServer(
  IDbContextFactory<AppDb> dbFactory,
  IOptionsMonitor<AppOptions> appOptions,
  IOptionsMonitor<OidcOptions> oidcOptions,
  ILogger<PublicServerSettingsProviderServer> logger,
  IPublicUrlProvider publicUrlProvider) : IPublicServerSettingsProvider
{
  private readonly IOptionsMonitor<AppOptions> _appOptions = appOptions;
  private readonly IDbContextFactory<AppDb> _dbFactory = dbFactory;
  private readonly ILogger<PublicServerSettingsProviderServer> _logger = logger;
  private readonly IOptionsMonitor<OidcOptions> _oidcOptions = oidcOptions;
  private readonly IPublicUrlProvider _publicUrlProvider = publicUrlProvider;

  public async Task<PublicServerSettings> GetPublicServerSettings()
  {
    var ssoEnabled = OpenIdConnectRegistration.IsConfigured(_oidcOptions.CurrentValue);

    try
    {
      var appOpts = _appOptions.CurrentValue;
      await using var db = await _dbFactory.CreateDbContextAsync();
      var hasUsers = await db.Users.AnyAsync();
      var registrationEnabled = appOpts.EnablePublicRegistration ||
        (!appOpts.DisableFirstUserSelfRegistration && !hasUsers);

      return new PublicServerSettings(
        IsPublicRegistrationEnabled: registrationEnabled,
        IsLocalRegistrationEnabled: registrationEnabled && !appOpts.DisableLocalAuth,
        IsSsoEnabled: ssoEnabled,
        DisableDesktopPreview: appOpts.DisableDesktopPreview,
        PublicBaseUrl: _publicUrlProvider.TryGetBaseUrl());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting public server settings.");
      return new PublicServerSettings(
        IsPublicRegistrationEnabled: false,
        IsLocalRegistrationEnabled: false,
        IsSsoEnabled: ssoEnabled,
        DisableDesktopPreview: _appOptions.CurrentValue.DisableDesktopPreview,
        PublicBaseUrl: _publicUrlProvider.TryGetBaseUrl());
    }
  }
}
