namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Reads the authoritative connection claim for the connection registry cache. Kept behind an
/// interface so the registry's cache-over-row contract can be tested without a database.
/// </summary>
public interface IDeviceConnectionSource
{
  /// <summary>
  /// Returns the connection id the device row currently names, or null when the device is unknown,
  /// offline, or holds no claim.
  /// </summary>
  Task<string?> GetCurrentConnectionId(Guid deviceId, CancellationToken cancellationToken);
}

public sealed class DeviceRowConnectionSource(IServiceScopeFactory scopeFactory) : IDeviceConnectionSource
{
  private readonly IServiceScopeFactory _scopeFactory = scopeFactory;

  public async Task<string?> GetCurrentConnectionId(Guid deviceId, CancellationToken cancellationToken)
  {
    // The registry is a singleton and AppDb is scoped, so each read takes a short scope rather
    // than holding one context for the server's lifetime.
    await using var scope = _scopeFactory.CreateAsyncScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    return await db.Devices
      .IgnoreQueryFilters()
      .Where(x => x.Id == deviceId && x.IsOnline)
      .Select(x => x.ConnectionId)
      .FirstOrDefaultAsync(cancellationToken);
  }
}
