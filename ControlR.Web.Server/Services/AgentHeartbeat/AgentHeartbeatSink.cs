using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Extensions.Dtos.Internal;
using ControlR.Web.Server.Services.DeviceManagement;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.AgentHeartbeat;

/// <summary>
///   Drains <see cref="IAgentHeartbeatQueue"/> and persists it, so the hub never touches the database on
///   the beat path.
/// </summary>
public class AgentHeartbeatSink(
  IAgentHeartbeatQueue heartbeatQueue,
  IDbContextFactory<AppDb> dbContextFactory,
  IHubContext<ViewerHub, IViewerHubClient> viewerHub,
  IDeviceConnectionRegistry deviceConnectionRegistry,
  IServiceScopeFactory scopeFactory,
  TimeProvider timeProvider,
  ILogger<AgentHeartbeatSink> logger) : BackgroundService
{
  private const int MaxItemsPerDrain = 5_000;
  private static readonly TimeSpan _drainCoalesceWindow = TimeSpan.FromSeconds(1);
  private static readonly TimeSpan _drainFailureBackoff = TimeSpan.FromSeconds(5);

  /// <summary>
  ///   Has to stay well inside Docker's 10 second stop grace, which nothing here overrides, because a
  ///   batch can need it twice: once for a cancelled drain and once for the final flush.
  /// </summary>
  private static readonly TimeSpan _shutdownPersistenceGrace = TimeSpan.FromSeconds(3);

  /// <summary>
  ///   Acknowledged beats discarded after persistence failed twice.
  ///   <see cref="IAgentHeartbeatQueue.DroppedCount"/> counts only capacity rejects, so loss needs both.
  /// </summary>
  private long _persistLostCount;

  internal long PersistLostCount => Interlocked.Read(ref _persistLostCount);

  /// <summary>
  ///   Empties the queue without waiting for the coalesce window. Used on shutdown, and by tests as the
  ///   pump seam.
  /// </summary>
  internal async Task Flush(CancellationToken cancellationToken = default)
  {
    // Loops until empty. One batch would leave the rest queued, and on shutdown those beats were already
    // acknowledged to their agents.
    while (await Drain(retryOnFailure: false, cancellationToken) == MaxItemsPerDrain)
    {
    }
  }

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    while (!stoppingToken.IsCancellationRequested)
    {
      try
      {
        await heartbeatQueue.WaitForEnqueue(stoppingToken);

        // Let beats already in flight land in this drain rather than starting another one.
        await Task.Delay(_drainCoalesceWindow, timeProvider, stoppingToken);

        // Keeps draining while batches fill, or the rest waits up to five minutes for another beat. The
        // stoppingToken check belongs here too, because Drain rescues every cancelled save under a fresh
        // grace and the shutdown would otherwise grind through the whole backlog before the final flush.
        while (!stoppingToken.IsCancellationRequested &&
               await Drain(retryOnFailure: true, stoppingToken) == MaxItemsPerDrain)
        {
        }
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        break;
      }
      catch (Exception ex)
      {
        logger.LogError(ex, "Unexpected error in the agent heartbeat sink. Backing off.");
        await Task.Delay(_drainFailureBackoff, timeProvider, stoppingToken).IgnoreOperationCanceledException();
      }
    }

    try
    {
      using var shutdownGrace = new CancellationTokenSource(_shutdownPersistenceGrace);
      await Flush(shutdownGrace.Token);
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Failed to flush the agent heartbeat queue during shutdown.");
    }

    logger.LogInformation(
      "Agent heartbeat sink stopped after dropping {DroppedCount} beats at a final queue depth of " +
      "{QueueCount}, and discarding {PersistLostCount} acknowledged beats whose persistence kept failing.",
      heartbeatQueue.DroppedCount,
      heartbeatQueue.Count,
      PersistLostCount);
  }

  private async Task ApplyBatch(List<AgentHeartbeatBatchItem> batch, CancellationToken cancellationToken)
  {
    var deviceIds = batch.Select(x => x.Dto.Id).ToList();

    await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

    // Auto-detection is off to save two passes per batch, so nothing below may assign before
    // DetectChanges without detecting again.
    db.ChangeTracker.AutoDetectChangesEnabled = false;

    // No user claims on this context means no tenant query filter, which is why the tenant check below is
    // explicit. OrderBy Id matches the batch order, so UPDATE lock order is stable and Postgres cannot
    // reach deadlock_detected.
    var devices = await db.Devices
      .IgnoreQueryFilters()
      .Include(x => x.Tags)
      .Where(x => deviceIds.Contains(x.Id))
      .OrderBy(x => x.Id)
      .ToListAsync(cancellationToken);

    var deviceLookup = devices.ToDictionary(x => x.Id);
    var applicable = new List<(Device Device, AgentHeartbeatBatchItem Item)>(batch.Count);

    foreach (var item in batch)
    {
      if (!deviceLookup.TryGetValue(item.Dto.Id, out var device))
      {
        logger.LogWarning(
          "Dropping heartbeat for device {DeviceId}. It is no longer in the database.",
          item.Dto.Id);
        continue;
      }

      if (device.TenantId != item.TenantId)
      {
        logger.LogWarning(
          "Dropping heartbeat for device {DeviceId}. Its tenant {DeviceTenantId} does not match the " +
          "tenant {ItemTenantId} authenticated on the connection.",
          item.Dto.Id,
          device.TenantId,
          item.TenantId);
        continue;
      }

      // The loaded row decides, not the cache. A superseded connection keeps its identity until its own
      // disconnect runs, so its beats still arrive, and this also stops LastSeen moving backwards past
      // the value a disconnect wrote.
      if (!device.IsOnline || device.ConnectionId != item.ConnectionId)
      {
        continue;
      }

      // ConnectionId, IsOnline, and PublicKey belong to the handshake and to MarkDeviceOffline. The
      // writer names every column it may write, so a new DTO field reaches none of them on its own.
      DevicePropertyWriter.ApplyDto(device, item.Dto);

      // Forward only. A beat queued before a disconnect would otherwise move the value the disconnect
      // wrote backwards and then be broadcast as the device coming back online.
      if (item.LastSeen > device.LastSeen)
      {
        device.LastSeen = item.LastSeen;
      }

      applicable.Add((device, item));
    }

    if (applicable.Count == 0)
    {
      return;
    }

    // Required with auto-detection off, or the assignments above are invisible to SaveChanges.
    db.ChangeTracker.DetectChanges();

    // Drives is the only collection a beat can change, and it does not report itself on the Device entry.
    // ToJson marks the owned entries Added and Deleted, leaving only the navigation's IsModified to test.
    // Testing every collection would walk the skip navigation per device and go quadratic, and a new
    // beat-written collection has to be added here.
    var modifiedDeviceIds = db.ChangeTracker
      .Entries<Device>()
      .Where(static x => x.State == EntityState.Modified ||
                         x.Collection(nameof(Device.Drives)).IsModified)
      .Select(static x => x.Entity.Id)
      .ToHashSet();

    if (modifiedDeviceIds.Count == 0)
    {
      return;
    }

    await db.SaveChangesAsync(cancellationToken);

    // Post-commit only. The rows are saved, so a fault here must not read as a persistence failure
    // and re-apply the batch. Log it and let the next beat republish.
    try
    {
      // The registry gate only proves registration at check time. A disconnect commits the offline row and
      // broadcasts it, so re-reading the columns it owns narrows the gap to between read and send, and the
      // device-access page renders this payload directly, where a stale live state outlasts a reload.
      var storedState = (await db.Devices
          .IgnoreQueryFilters()
          .AsNoTracking()
          .Where(x => modifiedDeviceIds.Contains(x.Id))
          .Select(x => new { x.Id, x.IsOnline, x.ConnectionId })
          .ToListAsync(cancellationToken))
        .ToDictionary(x => x.Id);

      await BroadcastChanges(
        applicable.Where(x =>
          modifiedDeviceIds.Contains(x.Device.Id) &&
          storedState.TryGetValue(x.Device.Id, out var row) &&
          row.IsOnline &&
          row.ConnectionId == x.Item.ConnectionId),
        cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      logger.LogWarning(ex, "Heartbeat batch committed but the post-save broadcast failed for {Count} devices.", modifiedDeviceIds.Count);
    }
  }

  /// <summary>
  ///   Viewers render live CPU, memory, and disk from this group, so a beat that moved anything is
  ///   forwarded from the committed row rather than the beat, which reports state as stored.
  /// </summary>
  private async Task BroadcastChanges(
    IEnumerable<(Device Device, AgentHeartbeatBatchItem Item)> changed,
    CancellationToken cancellationToken)
  {
    using var scope = scopeFactory.CreateScope();
    var agentVersionProvider = scope.ServiceProvider.GetRequiredService<IAgentVersionProvider>();

    foreach (var (device, item) in changed)
    {
      // Best-effort. The row is committed, so a throw for one device must not abort the batch or look
      // like a persistence failure.
      try
      {
        // Computed before the gate so that nothing is awaited between the gate and the send.
        var isOutdated = await agentVersionProvider.IsAgentOutdated(device.AgentVersion, cancellationToken);

        // Re-checked immediately before the send, because the save is where a disconnect can land.
        if (!await IsConnectionStillCurrent(item, cancellationToken))
        {
          continue;
        }

        await viewerHub.Clients
          .Group(HubGroupNames.DeviceHeartbeat(device.Id))
          .ReceiveDeviceUpdate(device.ToInternalResponseDto(isOutdated));
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        logger.LogWarning(ex, "Failed to broadcast a heartbeat update for device {DeviceId}.", device.Id);
      }
    }
  }

  private async Task<int> Drain(bool retryOnFailure, CancellationToken cancellationToken)
  {
    var batch = heartbeatQueue.DequeueBatch(MaxItemsPerDrain);
    if (batch.Count == 0)
    {
      return 0;
    }

    // Dequeue order varies between drains, and a varying lock order is how Postgres reaches 40P01,
    // which rolls back every device in the batch.
    batch.Sort(static (x, y) => x.Dto.Id.CompareTo(y.Dto.Id));

    try
    {
      await PersistBatch(batch, retryOnFailure, cancellationToken);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && retryOnFailure)
    {
      // The batch already left the queue and its agents were told it landed, so a SIGTERM mid-write
      // would discard it on an ordinary deploy. Finish it on a token the shutdown cannot cancel. Only the
      // main loop does this, since arming the shutdown flush again would make its budget unbounded.
      logger.LogInformation(
        "Shutdown cancelled a heartbeat drain of {BatchCount} beats partway through, finishing it on the shutdown grace.",
        batch.Count);
      using var grace = new CancellationTokenSource(_shutdownPersistenceGrace);
      await PersistBatch(batch, retryOnFailure: false, grace.Token);
    }

    return batch.Count;
  }

  private async Task<bool> IsConnectionStillCurrent(AgentHeartbeatBatchItem item, CancellationToken cancellationToken)
  {
    var currentConnection = await deviceConnectionRegistry.GetConnectionId(item.Dto.Id, cancellationToken);
    return currentConnection.IsSuccess && currentConnection.Value == item.ConnectionId;
  }

  private async Task PersistBatch(
    List<AgentHeartbeatBatchItem> batch,
    bool retryOnFailure,
    CancellationToken cancellationToken)
  {
    try
    {
      await ApplyBatch(batch, cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
    {
      // Npgsql throws TaskCanceledException for a command timeout even when the host is not
      // stopping, so only a cancelled token means shutdown.
      logger.LogError(ex, "Failed to persist a batch of {BatchCount} heartbeats.", batch.Count);

      if (!retryOnFailure)
      {
        Interlocked.Add(ref _persistLostCount, batch.Count);
        return;
      }

      // Usually transient. A retry costs one drain, and skipping it costs every device a stale LastSeen
      // for five minutes.
      await Task.Delay(_drainFailureBackoff, timeProvider, cancellationToken);

      try
      {
        await ApplyBatch(batch, cancellationToken);
      }
      catch (Exception retryEx) when (retryEx is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
      {
        // Nothing re-queues this batch, and writing it back is not the remedy because the queue's replace
        // does not compare LastSeen, so a stale beat would overwrite a newer one from the backoff. Counting
        // is what is left, and the rethrow keeps the outer backoff against a database that is still sick.
        Interlocked.Add(ref _persistLostCount, batch.Count);
        logger.LogError(
          retryEx,
          "Failed to re-persist a batch of {BatchCount} heartbeats. The batch is discarded, and the agents " +
          "that sent them were already told the beats landed.",
          batch.Count);
        throw;
      }
    }
  }
}
