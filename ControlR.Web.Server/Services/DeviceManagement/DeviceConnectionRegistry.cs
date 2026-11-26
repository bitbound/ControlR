using ControlR.Web.Server.Constants;
using Microsoft.Extensions.Caching.Hybrid;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Tracks the SignalR connection that currently belongs to each agent, so viewer forwarding does not
/// read the database per message. The device row is the authority. The in-process L1 serves a
/// single-instance server, and the Redis L2 serves the same reads once the server scales out.
/// </summary>
/// <remarks>
/// Members return tasks because the store behind them may be shared. The cached read reports absence
/// as a failure result, because a missing entry is an ordinary outcome and the caller falls back to the
/// device row. The two writes have no such outcome, and a store fault there is swallowed, because the
/// cache is an accelerator and the caller has already updated the row.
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
  // Ownership changes invalidate the entry on the owning node through Set/Remove, so a stale entry
  // only trails the row across nodes until its local TTL runs out.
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
    // The current owner decides. A stale disconnect names an older connection while a newer
    // handshake holds the claim, and removing by key alone would evict that claim. Absence is not a
    // newer owner: MarkDeviceOffline clears the row before calling this, so a read-through that
    // returns nothing must still drop the entry and broadcast the invalidation, not skip it.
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
      // The cache is an accelerator; the row is the authority and is already updated by the caller.
      // Cancellation is not a store fault and must propagate so shutdown is not swallowed.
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
      // The cache is an accelerator; the row is the authority and is already updated by the caller.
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
      // A Redis outage is a degraded, keep-taking-traffic state, so fall back to the row rather than
      // letting admission and forwarding fail with the L2. Cancellation propagates instead.
      return await _connectionSource.GetCurrentConnectionId(deviceId, cancellationToken);
    }
  }
}
