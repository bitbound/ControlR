using Microsoft.Extensions.Caching.Hybrid;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Tracks the SignalR connection that currently belongs to each agent. The device row is the
/// authority; this cache stands in front of it so beat admission and viewer forwarding do not read
/// the database per message. The in-process L1 serves a single-instance server, and the Redis L2
/// serves the same reads once the server scales out.
/// </summary>
/// <remarks>
/// <para>
/// Members return tasks because the store behind them may be shared. The cached read reports
/// absence as a failure result, because a missing entry is an ordinary outcome and the caller falls
/// back to the device row. The two writes have no such outcome, and a store fault there is
/// swallowed, because the cache is an accelerator and the caller has already updated the row.
/// </para>
/// <para>
/// A cached entry can trail the row by its local TTL. Wrongly accepting a stale beat is corrected
/// by the sink's post-save comparison, and a wrongly refused one self-heals because the agent
/// re-handshakes on <see cref="AgentHubRejectionReasons.ConnectionSuperseded"/>, so the refusal
/// path confirms against the row through <see cref="GetRowConnectionId"/> before it rejects.
/// </para>
/// </remarks>
public interface IDeviceConnectionRegistry
{
  Task<Result<string>> GetConnectionId(Guid deviceId, CancellationToken cancellationToken = default);

  /// <summary>
  /// Reads the connection claim straight from the device row, bypassing both cache levels. The
  /// caller is the beat refusal path, where acting on a stale cache entry would evict a live
  /// connection and cost the agent a re-handshake.
  /// </summary>
  Task<Result<string>> GetRowConnectionId(Guid deviceId, CancellationToken cancellationToken = default);

  Task Remove(Guid deviceId, string connectionId, CancellationToken cancellationToken = default);

  Task Set(Guid deviceId, string connectionId, CancellationToken cancellationToken = default);
}

public class HybridCacheDeviceConnectionRegistry(
  HybridCache cache,
  IDeviceConnectionSource connectionSource) : IDeviceConnectionRegistry
{
  // The TTLs sit above the 5-minute beat interval so the hot path is served from cache instead of
  // paying a row read per beat. Ownership changes invalidate the entry on the owning node through
  // Set/Remove, and the beat gate confirms against the row before it refuses, so a stale entry can
  // only ever cost one re-assert, never a wrongly refused live connection.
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

  public async Task<Result<string>> GetRowConnectionId(
    Guid deviceId,
    CancellationToken cancellationToken = default)
  {
    var connectionId = await _connectionSource.GetCurrentConnectionId(deviceId, cancellationToken);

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
      await _cache.RemoveAsync(Key(deviceId), cancellationToken);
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
      await _cache.SetAsync(Key(deviceId), connectionId, options: _entryOptions, cancellationToken: cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // The cache is an accelerator; the row is the authority and is already updated by the caller.
    }
  }

  private static string Key(Guid deviceId) => $"device-connection:{deviceId}";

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
          Key(deviceId),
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
