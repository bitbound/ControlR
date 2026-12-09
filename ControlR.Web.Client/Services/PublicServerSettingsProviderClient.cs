namespace ControlR.Web.Client.Services;

internal class PublicServerSettingsProviderClient(
  IControlrApi controlrApi,
  ILogger<PublicServerSettingsProviderClient> logger) : IPublicServerSettingsProvider
{
  private readonly IControlrApi _controlrApi = controlrApi;
  private readonly ILogger<PublicServerSettingsProviderClient> _logger = logger;
  private Task<InternalDtos.PublicServerSettings>? _cachedTask;

  public Task<InternalDtos.PublicServerSettings> GetPublicServerSettings()
  {
    if (_cachedTask is { } cached)
    {
      return cached;
    }

    var fetchTask = Fetch();
    _cachedTask = fetchTask;
    return fetchTask;
  }

  private async Task<InternalDtos.PublicServerSettings> Fetch()
  {
    try
    {
      var result = await _controlrApi.Internal.PublicServerSettings.GetPublicServerSettings();
      if (result.IsSuccess)
      {
        return result.Value;
      }

      _logger.LogError("Failed to get public server settings: {Reason}", result.Reason);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting public server settings.");
    }

    // A transient failure must not pin SSO state and the public origin for the app's lifetime, so
    // the next call retries instead of finding the failed task still cached.
    _cachedTask = null;
    return new InternalDtos.PublicServerSettings(
      IsPublicRegistrationEnabled: false,
      IsLocalRegistrationEnabled: false,
      IsSsoEnabled: false,
      DisableDesktopPreview: false,
      PublicBaseUrl: null);
  }
}
