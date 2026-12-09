namespace ControlR.Web.Client.Services;

internal class PublicServerSettingsProviderClient(
  IControlrApi controlrApi,
  ILogger<PublicServerSettingsProviderClient> logger) : IPublicServerSettingsProvider
{
  private readonly IControlrApi _controlrApi = controlrApi;
  private readonly ILogger<PublicServerSettingsProviderClient> _logger = logger;
  private Task<InternalDtos.PublicServerSettings>? _cachedTask;

  public async Task<InternalDtos.PublicServerSettings> GetPublicServerSettings()
  {
    if (_cachedTask is { } cached)
    {
      return await cached;
    }

    // Only a successful read is cached, so the next call retries a transient failure instead of
    // finding a failed read cached for the app's lifetime.
    var settings = await Fetch();
    if (settings is not null)
    {
      _cachedTask = Task.FromResult(settings);
      return settings;
    }

    return new InternalDtos.PublicServerSettings(
      IsPublicRegistrationEnabled: false,
      IsLocalRegistrationEnabled: false,
      IsSsoEnabled: false,
      DisableDesktopPreview: false,
      PublicBaseUrl: null);
  }

  private async Task<InternalDtos.PublicServerSettings?> Fetch()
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

    return null;
  }
}
