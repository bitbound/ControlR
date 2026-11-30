using ControlR.Web.Server.Constants;
using Microsoft.Extensions.Caching.Hybrid;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Tracks the SignalR connection that holds each device's claim, so a lookup does not have to read
/// the device row. The row is the authority and the cache only accelerates reads, so a missing entry
/// is a normal answer and not an error.
/// </summary>
/// <remarks>
/// Store faults are swallowed. A write leaves the updated row as the authority, and a read falls
/// back to the row. Cancellation propagates instead, so a shutdown is not mistaken for a store fault.
/// </remarks>
public interface IDeviceConnectionRegistry
{
  Task<Result<string>> GetConnectionId(Guid deviceId, CancellationToken cancellationToken = default);

  Task Remove(Guid deviceId, string connectionId, CancellationToken cancellationToken = default);

  Task Set(Guid deviceId, string connectionId, CancellationToken cancellationToken = default);
}

public class HybridCacheDeviceConnectionRegistry(
  HybridCache cache,
  IDeviceConnectionSource connectionSource) : IDeviceConnectionRegistry
{
  // Set and Remove only invalidate the entry on the node that owns the claim. A stale entry on
  // another node trails the row until the local expiration runs out.
  private static readonly HybridCacheEntryOptions _entryOptions = new()
  {
    Expiration = TimeSpan.FromMinutes(15),
    LocalCacheExpiration = TimeSpan.FromMinutes(5),
  };

  private readonly HybridCache _cache = cache;
  private readonly IDeviceConnectionSource _connectionSource = connectionSource;

  public async Task<Result<string>> GetConnectionId(
    Guid deviceId,
    CancellationToken cancellationToken = default)
  {
    var connectionId = await ReadCached(deviceId, cancellationToken);

    return ToResult(connectionId);
  }

  public async Task Remove(
    Guid deviceId,
    string connectionId,
    CancellationToken cancellationToken = default)
  {
    // Only the current owner may drop the entry. A stale disconnect names an older connection while
    // a newer handshake holds the claim, and removing by key alone would evict that claim. An empty
    // read is not a newer owner. MarkDeviceOffline clears the row before calling this, so the entry
    // still has to go.
    var current = await ReadCached(deviceId, cancellationToken);
    if (!string.IsNullOrEmpty(current) && current != connectionId)
    {
      return;
    }

    try
    {
      await _cache.RemoveAsync(CacheKeys.GetDeviceConnectionByDeviceId(deviceId), cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // The row is the authority and the caller has already updated it.
    }
  }

  public async Task Set(Guid deviceId, string connectionId, CancellationToken cancellationToken = default)
  {
    try
    {
      await _cache.SetAsync(
        CacheKeys.GetDeviceConnectionByDeviceId(deviceId),
        connectionId,
        options: _entryOptions,
        cancellationToken: cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // The row is the authority and the caller has already updated it.
    }
  }

  private static Result<string> ToResult(string? connectionId)
  {
    return string.IsNullOrWhiteSpace(connectionId)
      ? Result.Fail<string>("No agent connection is registered for this device.")
      : Result.Ok(connectionId);
  }

  private async Task<string?> ReadCached(Guid deviceId, CancellationToken cancellationToken)
  {
    try
    {
      return await _cache
        .GetOrCreateAsync(
          CacheKeys.GetDeviceConnectionByDeviceId(deviceId),
          deviceId,
          (id, ct) => new ValueTask<string?>(
            _connectionSource.GetCurrentConnectionId(id, ct)),
          options: _entryOptions,
          cancellationToken: cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // If the L2 is unreachable, read the row. The read still works, just slower.
      return await _connectionSource.GetCurrentConnectionId(deviceId, cancellationToken);
    }
  }
}
