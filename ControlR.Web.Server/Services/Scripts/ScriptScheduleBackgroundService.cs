using ControlR.Libraries.Hosting;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Sweeps for script schedules whose window has arrived and runs them. Several server instances can
/// run this at once; a schedule is claimed with a single guarded update, so only one of them executes
/// it and the others move on.
/// </summary>
public class ScriptScheduleBackgroundService(
  IDbContextFactory<AppDb> dbContextFactory,
  IScriptScheduleRunner runner,
  TimeProvider timeProvider,
  ILogger<PeriodicBackgroundService> logger)
  : PeriodicBackgroundService(TimeSpan.FromSeconds(30), true, timeProvider, logger)
{
  /// <summary>
  /// Outlives the longest command the schedule model allows (300 seconds) plus the transport grace the
  /// dispatcher adds, so a healthy run is never mistaken for an abandoned one.
  /// </summary>
  private static readonly TimeSpan _leaseDuration = TimeSpan.FromMinutes(10);

  private const int MaxSchedulesPerTick = 20;

  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly string _instanceId = $"{Environment.MachineName}-{Guid.NewGuid():N}";
  private readonly IScriptScheduleRunner _runner = runner;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task Sweep(CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();
    var claimed = new List<(Guid ScheduleId, long ClaimToken)>();

    await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
    {
      var due = await db.ScriptSchedules
        .IgnoreQueryFilters()
        .Where(x =>
          (x.ClaimExpiresAt == null || x.ClaimExpiresAt <= now) &&
          (x.RunOnDemand ||
           (x.IsEnabled && x.NextRunAt != null && x.NextRunAt <= now)))
        .OrderBy(x => x.NextRunAt)
        .Take(MaxSchedulesPerTick)
        .Select(x => new { x.Id, x.NextRunAt, x.IntervalMinutes, x.ClaimToken })
        .ToListAsync(cancellationToken);

      foreach (var schedule in due)
      {
        var claimToken = schedule.ClaimToken + 1;

        // A run-now on a schedule whose window has not arrived leaves the cadence alone. A window that
        // has arrived is advanced from now, so a server that was down for a day runs once instead of
        // once per missed window.
        var nextRunAt = schedule.NextRunAt is { } scheduledAt && scheduledAt <= now ?
          now.AddMinutes(schedule.IntervalMinutes) :
          schedule.NextRunAt;

        // The read above is only a candidate list. This update is the claim: it re-checks the lease and
        // the token it read, so the second of two instances racing for the same schedule writes nothing.
        var rows = await db.ScriptSchedules
          .IgnoreQueryFilters()
          .Where(x =>
            x.Id == schedule.Id &&
            x.ClaimToken == schedule.ClaimToken &&
            (x.ClaimExpiresAt == null || x.ClaimExpiresAt <= now) &&
            (x.RunOnDemand ||
             (x.IsEnabled && x.NextRunAt != null && x.NextRunAt <= now)))
          .ExecuteUpdateAsync(
            setters => setters
              .SetProperty(x => x.ClaimedBy, _instanceId)
              .SetProperty(x => x.ClaimExpiresAt, now + _leaseDuration)
              .SetProperty(x => x.ClaimToken, claimToken)
              .SetProperty(x => x.RunOnDemand, false)
              .SetProperty(x => x.LastRunAt, now)
              .SetProperty(x => x.NextRunAt, nextRunAt),
            cancellationToken);

        if (rows == 1)
        {
          claimed.Add((schedule.Id, claimToken));
        }
      }
    }

    foreach (var (scheduleId, claimToken) in claimed)
    {
      try
      {
        await _runner.RunAsync(scheduleId, _instanceId, claimToken, cancellationToken);
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
      {
        throw;
      }
      catch (Exception ex)
      {
        Logger.LogError(ex, "Error running script schedule {ScheduleId}.", scheduleId);
      }
    }
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await Sweep(stoppingToken);
  }
}
