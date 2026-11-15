using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Extensions.Dtos.Internal;
using ControlR.Web.Server.Services.DeviceManagement;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.AgentHeartbeat;

/// <summary>
///   Drains <see cref="IAgentHeartbeatQueue"/> and persists it. This is the only writer of beat
///   telemetry, so the hub never touches the database on the beat path.
/// </summary>
/// <remarks>
///   A drain issues one read and one write for the whole batch, then broadcasts to the viewer group
///   from the values it just committed. It deliberately never assigns <c>IsOnline</c> or
///   <c>ConnectionId</c>. Those belong to the connection handshake and to
///   <see cref="IDeviceManager.MarkDeviceOffline"/>.
/// </remarks>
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
  ///   How long the sink keeps persisting after the host asks it to stop. A batch can need this twice, once
  ///   for a drain the shutdown cancelled and once for the final flush, so the budget has to stay well inside
  ///   the container's stop grace. That grace is Docker's 10 second default, since neither the image nor the
  ///   compose file sets <c>stop_grace_period</c>, and a SIGKILL partway through discards what is left.
  /// </summary>
  private static readonly TimeSpan _shutdownPersistenceGrace = TimeSpan.FromSeconds(3);

  /// <summary>
  ///   Beats the agents were told had landed and then had discarded because persisting them failed twice.
  ///   The queue's own <see cref="IAgentHeartbeatQueue.DroppedCount"/> counts only capacity rejects, so
  ///   without this the one number the sink publishes about loss misses these entirely.
  /// </summary>
  private long _persistLostCount;

  internal long PersistLostCount => Interlocked.Read(ref _persistLostCount);

  /// <summary>
  ///   Empties the queue without waiting for the coalesce window. Used on shutdown so a deploy does not
  ///   discard a batch of <c>LastSeen</c> values, and by tests as the pump seam.
  /// </summary>
  internal async Task Flush(CancellationToken cancellationToken = default)
  {
    // Drains until empty, not one batch. Everything past a batch would be left in the queue, and on
    // shutdown that is telemetry the agent was already told had landed.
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

        // Keep draining while a batch fills up. Stopping at one batch when the queue is deeper would
        // park the rest until some agent beats again, which is five minutes. The cancellation test has to
        // be here and not only in the outer loop. Once the token is cancelled every later drain throws
        // straight back out of the save, and Drain rescues each of those under a fresh grace, so
        // without it the shutdown grinds through the whole backlog one batch at a time on an unbounded
        // budget and never reaches the final flush.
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

    // Nothing below this line may mutate a tracked entity after the DetectChanges call in ApplyBatch
    // without detecting again. Auto-detection is off so a batch pays one pass instead of three, and this
    // context belongs to the drain, so nothing outside it can see the stale snapshot.
    db.ChangeTracker.AutoDetectChangesEnabled = false;

    // The factory context carries no user claims, so the tenant query filter is absent. That is what
    // lets one drain serve every tenant, and it is why the tenant check below has to be explicit.
    // Order by Id so the change tracker materializes rows in the same order the batch is sorted, which
    // is the order SaveChanges emits its UPDATEs; without it the lock order varies between drains and
    // Postgres can reach deadlock_detected.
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

      // Condition the write on the loaded row, not the cache. A superseded connection keeps its
      // identity and its open socket until its own disconnect runs, so its beats still arrive here;
      // the row's ConnectionId is the authority for who owns the device right now, and it is already
      // loaded, so this costs no extra read. A beat queued before a disconnect also fails this check,
      // which keeps LastSeen from moving backwards past the value the disconnect wrote.
      if (!device.IsOnline || device.ConnectionId != item.ConnectionId)
      {
        continue;
      }

      // ConnectionId, IsOnline, and PublicKey belong to the handshake and to MarkDeviceOffline. The
      // beat DTO does not carry them today, and naming them here keeps a future field on that DTO from
      // quietly handing the agent a column it has never been allowed to write.
      DevicePropertyWriter.ApplyDto(
        db.Entry(device),
        item.Dto,
        nameof(Device.ConnectionId),
        nameof(Device.IsOnline),
        nameof(Device.PublicKey));
      DevicePropertyWriter.ApplyDrives(device, item.Dto.Drives);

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

    // Required, not an optimization. Auto-detection is off for this context, so without this the
    // assignments above would be invisible to SaveChanges.
    db.ChangeTracker.DetectChanges();

    // Drives is the only collection a beat can change, and it is the only one that does not report itself
    // on the Device entry. It is mapped with OwnsMany(...).ToJson(), so replacing it leaves the Device entry
    // Unchanged and marks the owned entries Added and Deleted instead, with only the navigation's own
    // IsModified flipping. Naming the navigation rather than testing every collection also keeps this off
    // the skip navigation, whose IsModified walks the tracked entries per device, which at a full batch
    // would be quadratic on a path that runs once a second. Anything else a beat can move is a scalar,
    // which the entry state already reports, so a new beat-written collection has to be added here.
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

    // Everything below is post-commit notification, not persistence. The rows are already saved, so a
    // fault here must not propagate as a persistence failure and trigger a retry that re-applies an
    // already-committed batch. Log and move on; the next beat republishes.
    try
    {
      // The registry gate inside BroadcastChanges only proves the connection was still registered at the
      // moment it was checked. A disconnect writes the offline row and broadcasts it together, so a device
      // taken offline just after that check would have this beat broadcast as live and could reach the viewer
      // group after the offline push. Reading back the two columns the disconnect owns shrinks that window to
      // a disconnect committing between this read and the send. The dashboard reloads from the server on any
      // push, so the surface that can keep the stale state is the device-access page, which assigns the pushed
      // payload straight into its view. The sink still never writes these columns.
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
  ///   Viewers render live CPU, memory, and disk from this group, so a beat that moved anything has to
  ///   be forwarded. The payload comes from the entity that was just committed rather than from the
  ///   beat, so online state is reported as stored rather than as claimed.
  /// </summary>
  private async Task BroadcastChanges(
    IEnumerable<(Device Device, AgentHeartbeatBatchItem Item)> changed,
    CancellationToken cancellationToken)
  {
    using var scope = scopeFactory.CreateScope();
    var agentVersionProvider = scope.ServiceProvider.GetRequiredService<IAgentVersionProvider>();

    foreach (var (device, item) in changed)
    {
      // A broadcast is best-effort and separate from persistence: the row is already committed, so a
      // gate read or send that throws for one device must not abort the rest of the batch or be
      // mistaken for a persistence failure that triggers a retry of already-saved rows.
      try
      {
        // Computed before the gate so that nothing is awaited between the gate and the send.
        var isOutdated = await agentVersionProvider.IsAgentOutdated(device.AgentVersion, cancellationToken);

        // Re-checked after the save, immediately before the send. The save is where a disconnect can
        // land, and a beat that saved just before one would otherwise broadcast the device as live.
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

    // Dequeue order is dictionary order, which varies between drains. Locking a batch's rows in a
    // varying order is how Postgres reaches 40P01 deadlock_detected, and that rolls back every device
    // in the batch.
    batch.Sort(static (x, y) => x.Dto.Id.CompareTo(y.Dto.Id));

    try
    {
      await PersistBatch(batch, retryOnFailure, cancellationToken);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && retryOnFailure)
    {
      // The batch is already out of the queue, and the agent holding each of these beats was told it
      // landed. Letting a SIGTERM that lands mid-write discard it costs a full batch of LastSeen values
      // on an ordinary deploy, so finish it on a token the shutdown cannot cancel. Only the main loop
      // gets this. The shutdown flush is itself the last chance, and re-arming on its own cancellation
      // would turn its bounded budget into an unbounded one.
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
      // Npgsql surfaces a command timeout as TaskCanceledException (an OCE) even though the host is not
      // stopping, so only a cancelled token means shutdown; a slow database must still retry/count.
      logger.LogError(ex, "Failed to persist a batch of {BatchCount} heartbeats.", batch.Count);

      if (!retryOnFailure)
      {
        Interlocked.Add(ref _persistLostCount, batch.Count);
        return;
      }

      // These failures are usually transient. Retrying costs one extra drain; not retrying costs every
      // device in the batch a stale LastSeen until its next beat, which is five minutes away.
      await Task.Delay(_drainFailureBackoff, timeProvider, cancellationToken);

      try
      {
        await ApplyBatch(batch, cancellationToken);
      }
      catch (Exception retryEx) when (retryEx is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
      {
        // The batch already left the queue and nothing puts it back, so every agent in it is holding an
        // acknowledgement the server never honoured. Re-queueing is not the remedy: the queue's replace
        // does not compare LastSeen, so a stale beat written back would overwrite a newer one that
        // arrived during the backoff. Counting it is what is available, and the rethrow keeps the outer
        // backoff that stops this looping against a database that is still sick.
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
