using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;
using ControlR.Web.Client.Services;

namespace ControlR.Web.Server.Services.Users;

internal class PublicServerSettingsProviderServer(
  IDbContextFactory<AppDb> dbFactory,
  IOptionsMonitor<AppOptions> appOptions,
  ILogger<PublicServerSettingsProviderServer> logger,
  IPublicUrlProvider publicUrlProvider) : IPublicServerSettingsProvider
{
  private readonly IOptionsMonitor<AppOptions> _appOptions = appOptions;
  private readonly IDbContextFactory<AppDb> _dbFactory = dbFactory;
  private readonly ILogger<PublicServerSettingsProviderServer> _logger = logger;
  private readonly IPublicUrlProvider _publicUrlProvider = publicUrlProvider;

  public async Task<PublicServerSettings> GetPublicServerSettings()
  {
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
        DisableDesktopPreview: appOpts.DisableDesktopPreview,
        PublicBaseUrl: _publicUrlProvider.TryGetBaseUrl());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting public server settings.");
      return new PublicServerSettings(
        IsPublicRegistrationEnabled: false,
        IsLocalRegistrationEnabled: false,
        DisableDesktopPreview: _appOptions.CurrentValue.DisableDesktopPreview,
        PublicBaseUrl: _publicUrlProvider.TryGetBaseUrl());
    }
  }
}
