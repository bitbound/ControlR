namespace ControlR.Web.Server.Services.Scripts;

public interface IScriptCatchUpService
{
  Task RunMissedForDevice(Guid deviceId, Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Finds the schedules that opted into catch-up and owe a device that just came online a run, then hands
/// each one to the ordinary dispatch path. Only a device that was offline at the last attempt, or has no
/// result at all, is re-run. A timeout may still have a spooled result on the way, so it waits for the
/// next scheduled window rather than risk running a script twice. A script that ran and failed is not
/// re-run.
/// </summary>
public sealed class ScriptCatchUpService(
  IDbContextFactory<AppDb> dbContextFactory,
  IScriptScheduleTargetResolver targetResolver,
  IScriptScheduleRunner runner,
  ILogger<ScriptCatchUpService> logger) : IScriptCatchUpService
{
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<ScriptCatchUpService> _logger = logger;
  private readonly IScriptScheduleRunner _runner = runner;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;

  public async Task RunMissedForDevice(Guid deviceId, Guid tenantId, CancellationToken cancellationToken)
  {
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

    var schedules = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == tenantId && x.IsEnabled && x.CatchUpMissedRuns && x.LastRunAt != null)
      .ToListAsync(cancellationToken);

    foreach (var schedule in schedules)
    {
      var deviceIds = await _targetResolver.ResolveDeviceIds(db, schedule, cancellationToken);
      if (!deviceIds.Contains(deviceId))
      {
        continue;
      }

      var latestStatus = await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.DeviceId == deviceId && x.Run!.ScheduleId == schedule.Id)
        .OrderByDescending(x => x.StartedAt)
        .Select(x => (ScriptRunResultStatus?)x.Status)
        .FirstOrDefaultAsync(cancellationToken);

      if (latestStatus is not (null or ScriptRunResultStatus.DeviceOffline))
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
