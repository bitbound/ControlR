namespace ControlR.Web.Client.Services;

internal class PublicServerSettingsProviderClient(
  IControlrApi controlrApi,
  ILogger<PublicServerSettingsProviderClient> logger) : IPublicServerSettingsProvider
{
  private readonly IControlrApi _controlrApi = controlrApi;
  private readonly ILogger<PublicServerSettingsProviderClient> _logger = logger;
  private Task<InternalDtos.PublicServerSettings?>? _cachedTask;

  public async Task<InternalDtos.PublicServerSettings> GetPublicServerSettings()
  {
    // The in-flight read is published before it is awaited. NavMenu and the page initialize in the
    // same render batch, so without this each issues its own request and one can fail while the
    // other succeeds, leaving the two showing different settings.
    _cachedTask ??= Fetch();

    var inFlight = _cachedTask;
    var settings = await inFlight;

    if (settings is null)
    {
      // Only a successful read stays cached, so the next call retries a transient failure instead of
      // finding a failed read cached for the app's lifetime. Clearing only this task keeps a newer
      // caller's in-flight read from being discarded by an older failure.
      if (ReferenceEquals(_cachedTask, inFlight))
      {
        _cachedTask = null;
      }

      return new InternalDtos.PublicServerSettings(
        IsPublicRegistrationEnabled: false,
        IsLocalRegistrationEnabled: false,
        IsSsoEnabled: false,
        DisableDesktopPreview: false,
        PublicBaseUrl: null);
    }

    return settings;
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
