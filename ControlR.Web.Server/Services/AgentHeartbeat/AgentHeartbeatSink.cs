using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Extensions.Dtos.Internal;
using ControlR.Web.Server.Services.AgentInstaller;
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
  IServiceScopeFactory scopeFactory,
  TimeProvider timeProvider,
  ILogger<AgentHeartbeatSink> logger) : BackgroundService
{
  private const int MaxItemsPerDrain = 5_000;
  private static readonly TimeSpan _drainCoalesceWindow = TimeSpan.FromSeconds(1);
  private static readonly TimeSpan _drainFailureBackoff = TimeSpan.FromSeconds(5);

  /// <summary>
  ///   Has to fit inside Docker's 10 second stop grace. A batch can need the grace twice, once for a
  ///   cancelled drain and once for the final flush.
  /// </summary>
  private static readonly TimeSpan _shutdownPersistenceGrace = TimeSpan.FromSeconds(3);

  /// <summary>
  ///   Acknowledged beats that persistence failed on twice.
  ///   <see cref="IAgentHeartbeatQueue.DroppedCount"/> counts only capacity rejects, so total loss
  ///   needs both counters.
  /// </summary>
  private long _persistLostCount;

  internal long PersistLostCount => Interlocked.Read(ref _persistLostCount);

  /// <summary>
  ///   Empties the queue without waiting for the coalesce window. Used on shutdown and by tests.
  /// </summary>
  internal async Task Flush(CancellationToken cancellationToken = default)
  {
    // Loops until empty. Beats left queued were already acknowledged to their agents.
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

        // Keeps draining while batches keep coming, so a backlog does not wait for the next beat.
        // The token check belongs here too, because Drain rescues every cancelled save under a fresh
        // grace, and without it the shutdown would grind through the whole backlog first.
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

    // No user claims on this context means no tenant query filter, so the tenant check below has to
    // be explicit.
    var devices = await db.Devices
      .IgnoreQueryFilters()
      .Include(x => x.Tags)
      .Where(x => deviceIds.Contains(x.Id))
      .ToListAsync(cancellationToken);

    var deviceLookup = devices.ToDictionary(x => x.Id);
    var keyIds = devices
      .Select(static x => x.AgentInstallerKeyId)
      .OfType<Guid>()
      .Distinct()
      .ToArray();

    var uninstallKeys = await db.AgentInstallerKeys
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => keyIds.Contains(x.Id) && x.RevokedAt != null)
      .ToDictionaryAsync(
        x => x.Id,
        cancellationToken);

    // Every beat is applied, but a device is announced once per drain. Keyed by device so the newest
    // beat is the one whose connection the broadcast is checked against.
    var applicable = new Dictionary<Guid, DeviceBeat>(batch.Count);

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

      // A beat older than the row's LastSeen is stale. Batching can place a drain after the
      // disconnect that stamped the later LastSeen.
      if (item.LastSeen < device.LastSeen)
      {
        continue;
      }

      if (device.AgentInstallerKeyId is { } keyId &&
          uninstallKeys.TryGetValue(keyId, out var key) &&
          InstallerKeyRevocationPolicy.Uninstalls(key))
      {
        continue;
      }

      DevicePropertyWriter.ApplyDto(device, item.Dto);

      // Every beat re-asserts these. Another writer can store a live device offline, and the next
      // beat corrects it.
      device.ConnectionId = item.ConnectionId;
      device.IsOnline = true;

      if (item.LastSeen > device.LastSeen)
      {
        device.LastSeen = item.LastSeen;
      }

      applicable[device.Id] = new DeviceBeat(device, item);
    }

    if (applicable.Count == 0)
    {
      return;
    }

    // Required with auto-detection off, or the assignments above are invisible to SaveChanges.
    db.ChangeTracker.DetectChanges();

    // Drives is the only collection a beat can change, and it does not report itself on the Device
    // entry, so the navigation's IsModified flag has to be tested directly. A new beat-written
    // collection needs a line here.
    var modifiedDeviceIds = db.ChangeTracker
      .Entries<Device>()
      .Where(static x => x.State == EntityState.Modified ||
                         x.Collection(nameof(Device.Drives)).IsModified)
      .Select(static x => x.Entity.Id)
      .ToHashSet();

    // A forced beat asks for the broadcast even when the row did not move, which a viewer refresh needs.
    var announceDeviceIds = batch
      .Where(static x => x.Dto.Force)
      .Select(static x => x.Dto.Id)
      .ToHashSet();
    announceDeviceIds.UnionWith(modifiedDeviceIds);

    if (announceDeviceIds.Count == 0)
    {
      return;
    }

    if (modifiedDeviceIds.Count > 0)
    {
      await db.SaveChangesAsync(cancellationToken);
    }

    // Post-commit only. A fault here must not look like a persistence failure, which would re-apply
    // the batch.
    try
    {
      // Re-read the columns this broadcast owns. A disconnect that committed and broadcast in the
      // meantime leaves a gap between that read and this send, and this narrows it.
      var storedState = (await db.Devices
          .IgnoreQueryFilters()
          .AsNoTracking()
          .Where(x => announceDeviceIds.Contains(x.Id))
          .Select(x => new { x.Id, x.IsOnline, x.ConnectionId })
          .ToListAsync(cancellationToken))
        .ToDictionary(x => x.Id);

      await BroadcastChanges(
        applicable.Values.Where(x =>
          announceDeviceIds.Contains(x.Device.Id) &&
          storedState.TryGetValue(x.Device.Id, out var row) &&
          row.IsOnline &&
          row.ConnectionId == x.Item.ConnectionId),
        cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      logger.LogWarning(ex, "Heartbeat batch committed but the post-save broadcast failed for {Count} devices.", announceDeviceIds.Count);
    }
  }

  /// <summary>
  ///   Forwards a beat that moved anything, using the committed row rather than the beat. The beat
  ///   reports what it saw, the row reports what was stored.
  /// </summary>
  private async Task BroadcastChanges(
    IEnumerable<DeviceBeat> changed,
    CancellationToken cancellationToken)
  {
    using var scope = scopeFactory.CreateScope();
    var agentVersionProvider = scope.ServiceProvider.GetRequiredService<IAgentVersionProvider>();

    foreach (var (device, item) in changed)
    {
      // Best-effort. The row is committed, so a throw for one device must not abort the batch.
      try
      {
        var isOutdated = await agentVersionProvider.IsAgentOutdated(device.AgentVersion, cancellationToken);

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

    // Beats apply in arrival order, so the newest beat for a device is what the row keeps.
    try
    {
      await PersistBatch(batch, retryOnFailure, cancellationToken);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && retryOnFailure)
    {
      // The batch left the queue and its agents were told it landed, so a SIGTERM mid-write would
      // drop it on an ordinary deploy. Finish it on a token the shutdown cannot cancel. Only the
      // main loop does this, since re-arming the grace in the shutdown flush would make the budget
      // unbounded.
      logger.LogInformation(
        "Shutdown cancelled a heartbeat drain of {BatchCount} beats partway through. Finishing it on the shutdown grace.",
        batch.Count);
      using var grace = new CancellationTokenSource(_shutdownPersistenceGrace);
      await PersistBatch(batch, retryOnFailure: false, grace.Token);
    }

    return batch.Count;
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

      // Usually transient. A retry costs one drain. Skipping it costs every device a stale
      // LastSeen for five minutes.
      await Task.Delay(_drainFailureBackoff, timeProvider, cancellationToken);

      try
      {
        await ApplyBatch(batch, cancellationToken);
      }
      catch (Exception retryEx) when (retryEx is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
      {
        // Re-queuing would let a stale beat overwrite a newer one that arrived during the backoff,
        // so count the loss and rethrow to keep the outer backoff.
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

  /// <summary>
  ///   A device row from this drain paired with the newest beat applied to it.
  /// </summary>
  private readonly record struct DeviceBeat(Device Device, AgentHeartbeatBatchItem Item);
}
