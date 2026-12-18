using System.Collections.Concurrent;
using System.Linq.Expressions;
using ControlR.Libraries.Hosting;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Ticks over script schedules: ends waiting rows past their deadline, claims the windows that have
/// arrived, and fires each. The runner writes the rows and pushes. Results arrive on the API controller.
/// </summary>
public class ScriptScheduleBackgroundService(
  IDbContextFactory<AppDb> dbContextFactory,
  IScriptScheduleRunner runner,
  TimeProvider timeProvider,
  ILogger<PeriodicBackgroundService> logger)
  : PeriodicBackgroundService(TimeSpan.FromSeconds(30), true, timeProvider, logger)
{
  private const int MaxConcurrentRuns = 4;
  private const int MaxSchedulesPerTick = 20;
  private const string UnreportedReason = "The device did not report a result before the deadline.";

  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly IScriptScheduleRunner _runner = runner;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task Sweep(CancellationToken cancellationToken)
  {
    var claimed = new List<Guid>();
    var started = new ConcurrentBag<Guid>();

    try
    {
      await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
      {
        await ExpireOverdueResults(db, cancellationToken);
        await ClaimDueSchedules(db, claimed, cancellationToken);
      }

      // Concurrent, so one slow schedule does not hold up the rest of the tick.
      await Parallel.ForEachAsync(
        claimed,
        new ParallelOptions
        {
          MaxDegreeOfParallelism = MaxConcurrentRuns,
          CancellationToken = cancellationToken,
        },
        async (scheduleId, ct) =>
        {
          // Recorded on entry, so a schedule cut off mid-run is not reported as one that never started.
          started.Add(scheduleId);
          try
          {
            await _runner.Run(scheduleId, ct);
          }
          catch (OperationCanceledException) when (ct.IsCancellationRequested)
          {
            throw;
          }
          catch (Exception ex)
          {
            // The claim already consumed the window, so a dispatch that wrote nothing leaves nothing behind.
            Logger.LogError(ex, "Error running script schedule {ScheduleId}.", scheduleId);
          }
        });
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      // A claim consumes the window, so a schedule claimed before shutdown and never run is gone unless it
      // is named here.
      var skipped = claimed.Except(started).ToArray();
      if (skipped.Length > 0)
      {
        Logger.LogWarning(
          "Script schedule sweep stopped during shutdown with {Count} claimed window(s) never started: {ScheduleIds}.",
          skipped.Length,
          string.Join(", ", skipped));
      }

      throw;
    }
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await Sweep(stoppingToken);
  }

  private async Task ClaimDueSchedules(AppDb db, List<Guid> claimed, CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();

    // The null-link arm claims a schedule whose script was removed behind its back, which a user delete
    // leaves enabled, so the runner's guard turns it off on the next tick instead of at its next window.
    Expression<Func<ScriptSchedule, bool>> IsDueAt(DateTimeOffset at) => x =>
      x.RunOnDemand ||
      (x.IsEnabled && x.ScriptId == null) ||
      (x.IsEnabled && x.NextRunAt != null && x.NextRunAt <= at);

    var candidates = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(IsDueAt(now))
      .OrderBy(x => x.NextRunAt)
      .Take(MaxSchedulesPerTick)
      .ToListAsync(cancellationToken);

    foreach (var schedule in candidates)
    {
      try
      {
        // Each claim stamps its own time, so the tail of a batch is not anchored to the start of the tick.
        var claimNow = _timeProvider.GetUtcNow();

        if (ScriptScheduleCadence.IsKnownTimeZone(schedule.TimeZoneId) is false)
        {
          // Left as the author set it, because an unreadable zone table makes every id unknown and a tick must
          // not turn off every schedule.
          Logger.LogWarning(
            "Script schedule {ScheduleId} named {ScheduleName} was skipped because the operating system cannot resolve the time zone {TimeZoneId}.",
            schedule.Id,
            schedule.Name,
            schedule.TimeZoneId);

          continue;
        }

        // Counting from the anchor is what lets an outage skip its missed windows and keep the hour.
        var nextRunAt = schedule.NextRunAt is { } scheduledAt && scheduledAt <= claimNow ?
          ScriptScheduleCadence.NextWindowAfter(schedule, claimNow) :
          schedule.NextRunAt;

        // The claim is this update. Moving the window past the claim instant makes a second instance write none.
        var rows = await db.ScriptSchedules
          .IgnoreQueryFilters()
          .Where(x => x.Id == schedule.Id)
          .Where(IsDueAt(claimNow))
          .ExecuteUpdateCompat(
            db,
            query => query.ExecuteUpdateAsync(
              setters => setters
                .SetProperty(x => x.RunOnDemand, false)
                .SetProperty(x => x.LastRunAt, claimNow)
                .SetProperty(x => x.NextRunAt, nextRunAt),
              cancellationToken),
            entity =>
            {
              entity.RunOnDemand = false;
              entity.LastRunAt = claimNow;
              entity.NextRunAt = nextRunAt;
            },
            cancellationToken);

        if (rows == 1)
        {
          claimed.Add(schedule.Id);
        }
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        Logger.LogWarning(ex, "Script schedule {ScheduleId} was skipped for this tick.", schedule.Id);
      }
    }
  }

  /// <summary>
  /// Ends a waiting row that never reported back. This is the server giving up on expecting a report, not
  /// a claim about what the device did. A late agent report still overwrites it.
  /// </summary>
  private async Task ExpireOverdueResults(AppDb db, CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();

    await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        (x.Status == ScriptRunResultStatus.Created || x.Status == ScriptRunResultStatus.Dispatched) &&
        x.Deadline < now)
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.Status, ScriptRunResultStatus.TimedOut)
            .SetProperty(x => x.FinishedAt, now)
            .SetProperty(x => x.Reason, UnreportedReason),
          cancellationToken),
        entity =>
        {
          entity.Status = ScriptRunResultStatus.TimedOut;
          entity.FinishedAt = now;
          entity.Reason = UnreportedReason;
        },
        cancellationToken);
  }
}
