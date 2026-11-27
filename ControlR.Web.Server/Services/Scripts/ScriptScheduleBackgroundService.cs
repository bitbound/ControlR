using System.Linq.Expressions;
using ControlR.Libraries.Hosting;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Ticks over script schedules. A tick expires device rows past their deadline, then dispatches the
/// schedules whose window has arrived. Results arrive on the API controller, not here.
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

  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly IScriptScheduleRunner _runner = runner;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task Sweep(CancellationToken cancellationToken)
  {
    List<Guid> claimed;

    await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
    {
      await ExpireOverdueResults(db, cancellationToken);
      claimed = await ClaimDueSchedules(db, cancellationToken);
    }

    // Dispatches run concurrently rather than one after another, so one slow schedule does not hold up
    // the rest of the tick.
    await Parallel.ForEachAsync(
      claimed,
      new ParallelOptions
      {
        MaxDegreeOfParallelism = MaxConcurrentRuns,
        CancellationToken = cancellationToken,
      },
      async (scheduleId, ct) =>
      {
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
          // The window was consumed by the claim. A dispatch that failed before writing any row leaves
          // nothing behind, and the next window runs normally.
          Logger.LogError(ex, "Error running script schedule {ScheduleId}.", scheduleId);
        }
      });
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await Sweep(stoppingToken);
  }

  private async Task<List<Guid>> ClaimDueSchedules(AppDb db, CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();

    // A schedule with a device still waiting on a result is left alone, so a short interval cannot stack
    // runs of a long script on one device. Its window stays in the past and the next tick retries it.
    Expression<Func<ScriptSchedule, bool>> IsDueAt(DateTimeOffset at) => x =>
      (x.RunOnDemand ||
       (x.IsEnabled && x.NextRunAt != null && x.NextRunAt <= at)) &&
      !db.ScriptRuns
        .IgnoreQueryFilters()
        .Any(run => run.ScheduleId == x.Id &&
          run.Results.Any(result =>
            result.Status == ScriptRunResultStatus.Pending ||
            result.Status == ScriptRunResultStatus.Dispatched));

    var candidates = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(IsDueAt(now))
      .OrderBy(x => x.NextRunAt)
      .Take(MaxSchedulesPerTick)
      .Select(x => new { x.Id, x.NextRunAt, x.IntervalMinutes })
      .ToListAsync(cancellationToken);

    var claimed = new List<Guid>();

    foreach (var schedule in candidates)
    {
      // The batch can take seconds. Each claim stamps its own time so the tail of the batch does not get
      // a next window anchored to the start of the tick.
      var claimNow = _timeProvider.GetUtcNow();

      // A run-now whose window has not arrived leaves the cadence alone. A window that has arrived is
      // advanced from the claim time, so a server that was down for a day runs once instead of once per
      // missed window.
      var nextRunAt = schedule.NextRunAt is { } scheduledAt && scheduledAt <= claimNow ?
        claimNow.AddMinutes(schedule.IntervalMinutes) :
        schedule.NextRunAt;

      // This update is the whole claim. It clears the run-now flag and moves the window at least the
      // minimum interval into the future, which makes the schedule not due. A second instance re-checking
      // the same due test therefore writes nothing, and the interval floor of one minute guarantees the
      // advanced window cannot come due again inside this tick.
      var rows = await db.ScriptSchedules
        .IgnoreQueryFilters()
        .Where(x => x.Id == schedule.Id)
        .Where(IsDueAt(claimNow))
        .ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.RunOnDemand, false)
            .SetProperty(x => x.LastRunAt, claimNow)
            .SetProperty(x => x.NextRunAt, nextRunAt),
          cancellationToken);

      if (rows == 1)
      {
        claimed.Add(schedule.Id);
      }
    }

    return claimed;
  }

  /// <summary>
  /// Ends a device row the agent never reported on. The deadline is the dispatch cutoff plus room for the
  /// upload to arrive, and the cutoff is whichever comes first of the author's timeout and the next
  /// scheduled window, so this ends both a script that hung and a schedule that fell behind. The agent
  /// reports its own timeouts, so a row reaching here means nothing came back at all.
  /// </summary>
  private async Task ExpireOverdueResults(AppDb db, CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();

    await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        (x.Status == ScriptRunResultStatus.Pending || x.Status == ScriptRunResultStatus.Dispatched) &&
        x.Deadline < now)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.Status, ScriptRunResultStatus.TimedOut)
          .SetProperty(x => x.FinishedAt, now),
        cancellationToken);
  }
}
