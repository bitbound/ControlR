using System.Linq.Expressions;
using ControlR.Libraries.Hosting;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Sweeps for script schedules whose window has arrived and runs them. Several server instances can
/// run this at once; a schedule is claimed with a single guarded update, so only one of them executes
/// it and the others move on. The sweep also reconciles runs whose holder died before finishing them.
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

  /// <summary>
  /// How long a dispatched row waits for the agent's receipt acknowledgment before the push is treated
  /// as lost. Matches the runner's dispatch clock.
  /// </summary>
  private static readonly TimeSpan _ackWindow = TimeSpan.FromMinutes(1);

  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly string _instanceId = $"{Environment.MachineName}-{Guid.NewGuid():N}";
  private readonly IScriptScheduleRunner _runner = runner;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task Sweep(CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();
    List<ClaimedSchedule> claimed;

    await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
    {
      await ReconcileStrandedRuns(db, now, cancellationToken);
      await ReconcileDeadlines(db, now, cancellationToken);
      await RecomputeInProgressRuns(db, now, cancellationToken);
      claimed = await ClaimDueSchedules(db, now, cancellationToken);
    }

    // Claimed schedules run concurrently rather than one after another. A serial loop lets one slow
    // device stall every schedule behind it, and the leases of the schedules still waiting lapse.
    await Parallel.ForEachAsync(
      claimed,
      new ParallelOptions
      {
        MaxDegreeOfParallelism = MaxConcurrentRuns,
        CancellationToken = cancellationToken,
      },
      async (claim, ct) =>
      {
        // A claim may have waited behind other runs long enough for its lease to lapse. Renew it
        // before dispatching. A failed renewal means another instance took the schedule and runs it.
        if (!await RenewClaim(claim, ct))
        {
          return;
        }

        try
        {
          await _runner.Run(claim.ScheduleId, _instanceId, claim.ClaimToken, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
          throw;
        }
        catch (Exception ex)
        {
          Logger.LogError(ex, "Error running script schedule {ScheduleId}.", claim.ScheduleId);
          await UndoClaim(claim, ct);
        }
      });
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await Sweep(stoppingToken);
  }

  private async Task<List<ClaimedSchedule>> ClaimDueSchedules(
    AppDb db,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    var claimed = new List<ClaimedSchedule>();

    // The candidate scan and each claim apply the same due test, each at its own instant.
    static Expression<Func<ScriptSchedule, bool>> IsDueAt(DateTimeOffset at) => x =>
      (x.ClaimExpiresAt == null || x.ClaimExpiresAt <= at) &&
      (x.RunOnDemand ||
       (x.IsEnabled && x.NextRunAt != null && x.NextRunAt <= at));

    var due = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(IsDueAt(now))
      .OrderBy(x => x.NextRunAt)
      .Take(MaxSchedulesPerTick)
      .Select(x => new { x.Id, x.NextRunAt, x.IntervalMinutes, x.ClaimToken, x.RunOnDemand, x.LastRunAt })
      .ToListAsync(cancellationToken);

    foreach (var schedule in due)
    {
      // The claim batch can take seconds. Each claim stamps its own time so the tail of the batch
      // does not get a lease and a next window anchored to the start of the sweep.
      var claimNow = _timeProvider.GetUtcNow();
      var claimToken = schedule.ClaimToken + 1;

      // A run-now on a schedule whose window has not arrived leaves the cadence alone. A window that
      // has arrived is advanced from the claim time, so a server that was down for a day runs once
      // instead of once per missed window.
      var nextRunAt = schedule.NextRunAt is { } scheduledAt && scheduledAt <= claimNow ?
        claimNow.AddMinutes(schedule.IntervalMinutes) :
        schedule.NextRunAt;

      // The read above is only a candidate list. This update is the claim: it re-checks the lease and
      // the token it read, so the second of two instances racing for the same schedule writes nothing.
      var rows = await db.ScriptSchedules
        .IgnoreQueryFilters()
        .Where(x => x.Id == schedule.Id && x.ClaimToken == schedule.ClaimToken)
        .Where(IsDueAt(claimNow))
        .ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.ClaimedBy, _instanceId)
            .SetProperty(x => x.ClaimExpiresAt, claimNow.Add(ScriptSchedule.LeaseDuration))
            .SetProperty(x => x.ClaimToken, claimToken)
            .SetProperty(x => x.RunOnDemand, false)
            .SetProperty(x => x.LastRunAt, claimNow)
            .SetProperty(x => x.NextRunAt, nextRunAt),
          cancellationToken);

      if (rows == 1)
      {
        claimed.Add(new ClaimedSchedule(
          schedule.Id,
          claimToken,
          schedule.RunOnDemand,
          schedule.NextRunAt,
          schedule.LastRunAt));
      }
    }

    return claimed;
  }

  /// <summary>
  /// Derives the counts and terminal status of every run whose dispatch is done but that is still in
  /// progress. Results are written by the intake endpoint as they arrive; this is the single place that
  /// turns those rows into a run total, so a fleet finishing together costs one batched aggregate per
  /// tick rather than a recompute per result.
  /// </summary>
  private async Task RecomputeInProgressRuns(
    AppDb db,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    var runIds = await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.Status == ScriptRunStatus.InProgress && x.DispatchCompleted)
      .Select(x => x.Id)
      .ToListAsync(cancellationToken);

    if (runIds.Count > 0)
    {
      await ScriptRunAggregator.RecomputeRuns(db, runIds, now, cancellationToken);
    }
  }

  /// <summary>
  /// Expires device rows on the server's own clock, without waiting for the agent. A dispatched row that
  /// never acknowledged is a lost push; a running row past its deadline is a timeout. The run aggregate is
  /// then derived from the rows. This is a reconciliation pass, not a wait.
  /// </summary>
  private async Task ReconcileDeadlines(
    AppDb db,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    var ackCutoff = now - _ackWindow;

    var lostRunIds = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.Status == ScriptRunResultStatus.Dispatched && x.StartedAt < ackCutoff)
      .Select(x => x.RunId)
      .Distinct()
      .ToListAsync(cancellationToken);

    var expiredRunIds = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.Status == ScriptRunResultStatus.Running && x.Deadline < now)
      .Select(x => x.RunId)
      .Distinct()
      .ToListAsync(cancellationToken);

    if (lostRunIds.Count > 0)
    {
      await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.Status == ScriptRunResultStatus.Dispatched && x.StartedAt < ackCutoff)
        .ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.Status, ScriptRunResultStatus.NoResponse)
            .SetProperty(x => x.Reason, "The device did not acknowledge the dispatch.")
            .SetProperty(x => x.FinishedAt, now),
          cancellationToken);
    }

    if (expiredRunIds.Count > 0)
    {
      await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.Status == ScriptRunResultStatus.Running && x.Deadline < now)
        .ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.Status, ScriptRunResultStatus.TimedOut)
            .SetProperty(x => x.TimedOut, true)
            .SetProperty(x => x.FinishedAt, now),
          cancellationToken);
    }

  }

  /// <summary>
  /// A holder that died or lost its claim leaves its run InProgress with nothing left to finalize it.
  /// Once no live claim matches the run's token, the sweep gives the run a terminal status.
  /// </summary>
  private async Task ReconcileStrandedRuns(
    AppDb db,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    var reconciled = await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(r => r.Status == ScriptRunStatus.InProgress)
      .Where(r => !r.DispatchCompleted)
      .Where(r => !db.ScriptSchedules
        .IgnoreQueryFilters()
        .Any(s =>
          s.Id == r.ScheduleId &&
          s.ClaimToken == r.ScheduleClaimToken &&
          s.ClaimExpiresAt > now))
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(r => r.Status, ScriptRunStatus.Canceled)
          .SetProperty(r => r.FinishedAt, now),
        cancellationToken);

    if (reconciled > 0)
    {
      Logger.LogWarning(
        "Reconciled {Count} script run(s) left in progress by a lost claim.",
        reconciled);
    }
  }

  private async Task<bool> RenewClaim(ClaimedSchedule claim, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var rows = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(x => x.Id == claim.ScheduleId && x.ClaimedBy == _instanceId && x.ClaimToken == claim.ClaimToken)
      .ExecuteUpdateAsync(
        setters => setters.SetProperty(
          x => x.ClaimExpiresAt,
          _timeProvider.GetUtcNow().Add(ScriptSchedule.LeaseDuration)),
        cancellationToken);

    return rows == 1;
  }

  /// <summary>
  /// Puts a failed claim back the way it was found so the next tick retries the window instead of
  /// hiding it behind an advanced LastRunAt and a lease nobody releases. A run-now that arrived
  /// while the run was failing is kept, since it is a fresh request.
  /// </summary>
  private async Task UndoClaim(ClaimedSchedule claim, CancellationToken cancellationToken)
  {
    try
    {
      await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

      await db.ScriptSchedules
        .IgnoreQueryFilters()
        .Where(x => x.Id == claim.ScheduleId && x.ClaimedBy == _instanceId && x.ClaimToken == claim.ClaimToken)
        .ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.ClaimedBy, (string?)null)
            .SetProperty(x => x.ClaimExpiresAt, (DateTimeOffset?)null)
            .SetProperty(x => x.RunOnDemand, x => x.RunOnDemand || claim.RunOnDemand)
            .SetProperty(x => x.NextRunAt, claim.NextRunAt)
            .SetProperty(x => x.LastRunAt, claim.LastRunAt),
          cancellationToken);
    }
    catch (Exception ex)
    {
      Logger.LogError(
        ex,
        "Unable to release the claim on script schedule {ScheduleId} after a failed run.",
        claim.ScheduleId);
    }
  }

  private sealed record ClaimedSchedule(
    Guid ScheduleId,
    long ClaimToken,
    bool RunOnDemand,
    DateTimeOffset? NextRunAt,
    DateTimeOffset? LastRunAt);
}
