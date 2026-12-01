using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Constants;

namespace ControlR.Web.Server.Services.Scripts;

public interface IScriptCatchUpService
{
  Task RunMissedForDevice(Guid deviceId, Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Runs the latest missed window for a device that came back online, on schedules that opted in and only
/// where that device's last attempt never executed. One pass per device at a time within this server
/// instance, so a reconnect that produces several handshakes cannot dispatch the same script twice.
/// </summary>
public sealed class ScriptCatchUpService(
  IDbContextFactory<AppDb> dbContextFactory,
  IScriptScheduleTargetResolver targetResolver,
  IScriptScheduleRunner runner,
  IAsyncLock asyncLock,
  ILogger<ScriptCatchUpService> logger) : IScriptCatchUpService
{
  private readonly IAsyncLock _asyncLock = asyncLock;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<ScriptCatchUpService> _logger = logger;
  private readonly IScriptScheduleRunner _runner = runner;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;

  public async Task RunMissedForDevice(Guid deviceId, Guid tenantId, CancellationToken cancellationToken)
  {
    // The read of the last result and the insert of a new one are not atomic, and nothing in the schema
    // stops two rows for one schedule and device, so the lock has to span both.
    await using var deviceLock = await _asyncLock.Acquire(LockKeys.GetScriptCatchUpDevice(deviceId), cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var deviceIsOnline = await db.Devices
      .IgnoreQueryFilters()
      .AnyAsync(
        x => x.Id == deviceId && x.TenantId == tenantId && x.IsOnline && x.ConnectionId != null,
        cancellationToken);

    if (!deviceIsOnline)
    {
      return;
    }

    var schedules = await _targetResolver.ResolveSchedulesForDevice(db, tenantId, deviceId, cancellationToken);

    foreach (var schedule in schedules.Where(x => x.IsEnabled && x.CatchUpMissedRuns && x.LastRunAt is not null))
    {
      var latestStatus = await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.DeviceId == deviceId && x.Run!.ScheduleId == schedule.Id)
        .OrderByDescending(x => x.StartedAt)
        .Select(x => (ScriptRunResultStatus?)x.Status)
        .FirstOrDefaultAsync(cancellationToken);

      // Expired and NotDelivered both mean the script never ran, so the window is still owed. Every other
      // answer, including a timeout, may have executed something.
      if (latestStatus is not (
        null or
        ScriptRunResultStatus.DeviceOffline or
        ScriptRunResultStatus.Expired or
        ScriptRunResultStatus.NotDelivered))
      {
        continue;
      }

      try
      {
        await _runner.RunForDevice(schedule.Id, deviceId, cancellationToken);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(
          ex,
          "Catch-up dispatch failed for schedule {ScheduleId} on device {DeviceId}.",
          schedule.Id,
          deviceId);
      }
    }
  }
}
