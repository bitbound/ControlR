using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Pwsh;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Executes one schedule that has already been claimed: resolves its targets, re-checks that the
/// identity stored on the schedule still reaches each device, and records what came back.
/// </summary>
public interface IScriptScheduleRunner
{
  /// <summary>
  /// Runs <paramref name="scheduleId"/> as the holder of <paramref name="claimToken"/>. Returns null
  /// when the claim no longer belongs to <paramref name="claimedBy"/>, which means another instance
  /// took the schedule over and nothing was dispatched.
  /// </summary>
  Task<ScriptRun?> Run(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    CancellationToken cancellationToken);
}

/// <inheritdoc cref="IScriptScheduleRunner"/>
public sealed class ScriptScheduleRunner(
  IDbContextFactory<AppDb> dbContextFactory,
  IServiceScopeFactory scopeFactory,
  IScriptScheduleTargetResolver targetResolver,
  TimeProvider timeProvider,
  ILogger<ScriptScheduleRunner> logger) : IScriptScheduleRunner
{
  private const int DispatchParallelism = 4;

  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<ScriptScheduleRunner> _logger = logger;
  private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;
  private readonly TimeProvider _timeProvider = timeProvider;

  /// <inheritdoc/>
  public async Task<ScriptRun?> Run(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    CancellationToken cancellationToken)
  {
    ScriptRun run;
    ScriptSchedule? schedule;
    List<Guid> deviceIds;

    await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
    {
      schedule = await db.ScriptSchedules
        .IgnoreQueryFilters()
        .Include(x => x.Targets)
        .FirstOrDefaultAsync(
          x => x.Id == scheduleId && x.ClaimedBy == claimedBy && x.ClaimToken == claimToken,
          cancellationToken);

      if (schedule is null)
      {
        return null;
      }

      deviceIds = await _targetResolver.ResolveDeviceIds(db, schedule, cancellationToken);

      run = new ScriptRun
      {
        TenantId = schedule.TenantId,
        ScheduleId = schedule.Id,
        StartedAt = _timeProvider.GetUtcNow(),
        Status = ScriptRunStatus.InProgress,
        TotalTargets = deviceIds.Count,
        ScheduleClaimToken = claimToken,
      };

      db.ScriptRuns.Add(run);

      // Persisted before anything is dispatched. A process that dies mid-run leaves the row in
      // progress, which the sweep reconciles once the claim is gone.
      await db.SaveChangesAsync(cancellationToken);
    }

    try
    {
      ScriptScheduleContext context;

      await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
      {
        context = await LoadContext(db, schedule, deviceIds, cancellationToken);
      }

      if (run.TotalTargets == 0)
      {
        // Every target was lost since the schedule was saved. A green Completed run here would hide
        // that the schedule stopped reaching anything.
        _logger.LogWarning(
          "Schedule {ScheduleId} resolved to no devices. Marking the run failed.",
          scheduleId);

        return await FinalizeRun(scheduleId, run.Id, claimedBy, claimToken, ScriptRunStatus.Failed, cancellationToken);
      }

      if (context.ScriptContent is null)
      {
        _logger.LogWarning(
          "Schedule {ScheduleId} points at script {ScriptId}, which no longer exists. Marking the run failed.",
          scheduleId,
          run.ScheduleId);

        return await FinalizeRun(scheduleId, run.Id, claimedBy, claimToken, ScriptRunStatus.Failed, cancellationToken);
      }

      var lostClaim = false;

      await Parallel.ForEachAsync(
        context.Devices,
        new ParallelOptions
        {
          MaxDegreeOfParallelism = DispatchParallelism,
          CancellationToken = cancellationToken,
        },
        async (device, deviceToken) =>
        {
          if (Volatile.Read(ref lostClaim))
          {
            return;
          }

          if (!await RenewClaim(scheduleId, claimedBy, claimToken, deviceToken))
          {
            // Another instance took the schedule over. Writing more results would describe a run nobody
            // is tracking anymore.
            Volatile.Write(ref lostClaim, true);
            return;
          }

          await RecordResult(run, context, device, deviceToken);
        });

      var status = Volatile.Read(ref lostClaim) ?
        ScriptRunStatus.Canceled :
        await DecideStatus(run.Id, cancellationToken);

      return await FinalizeRun(scheduleId, run.Id, claimedBy, claimToken, status, cancellationToken);
    }
    catch (Exception ex)
    {
      // A run that was created has to reach a terminal status even when dispatch is cut short by
      // shutdown or an unexpected failure, or it reports InProgress forever and holds the lease.
      var status = ex is OperationCanceledException && cancellationToken.IsCancellationRequested ?
        ScriptRunStatus.Canceled :
        ScriptRunStatus.Failed;

      await TryFinalize(scheduleId, run.Id, claimedBy, claimToken, status);
      throw;
    }
  }

  private static ScriptRunResultStatus MapFailure(DeviceOperationFailure failure) =>
    failure switch
    {
      DeviceOperationFailure.DeviceNotFound => ScriptRunResultStatus.DeviceNotFound,
      DeviceOperationFailure.Forbidden => ScriptRunResultStatus.Unauthorized,
      DeviceOperationFailure.DeviceOffline => ScriptRunResultStatus.DeviceOffline,
      DeviceOperationFailure.Cancelled => ScriptRunResultStatus.Canceled,
      DeviceOperationFailure.RemoteFailure => ScriptRunResultStatus.Failed,
      DeviceOperationFailure.NoResponse => ScriptRunResultStatus.NoResponse,
      _ => ScriptRunResultStatus.Unexpected,
    };

  private async Task<ScriptRunStatus> DecideStatus(Guid runId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var counters = await db.ScriptRuns
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == runId)
      .Select(x => new { x.TotalTargets, x.CompletedCount, x.FailedCount, x.SkippedCount })
      .FirstOrDefaultAsync(cancellationToken);

    if (counters is null)
    {
      return ScriptRunStatus.Failed;
    }

    // A run whose every device was offline, gone, or unreachable accomplished nothing. Calling that
    // Completed would put a green chip next to the per-device rows that say otherwise.
    if (counters.CompletedCount == 0)
    {
      return ScriptRunStatus.Failed;
    }

    return counters.FailedCount > 0 || counters.SkippedCount > 0 ?
      ScriptRunStatus.PartiallyCompleted :
      ScriptRunStatus.Completed;
  }

  /// <summary>
  /// Turns off a schedule whose creator is gone for good. Otherwise it keeps firing every interval
  /// only to record one Unauthorized row per device, with nothing in the tenant's list saying why.
  /// A lockout is deliberately not treated this way, since it can end.
  /// </summary>
  private async Task DisableOrphanedSchedule(
    AppDb db,
    ScriptSchedule schedule,
    CancellationToken cancellationToken)
  {
    await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(x => x.Id == schedule.Id && x.ClaimToken == schedule.ClaimToken)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.IsEnabled, false)
          .SetProperty(x => x.NextRunAt, (DateTimeOffset?)null),
        cancellationToken);
  }

  private async Task<(ScriptRunResultStatus Status, string? Reason, PwshExecuteResponseDto? Payload)> EvaluateAndDispatch(
    ScriptScheduleContext context,
    Device device,
    CancellationToken cancellationToken)
  {
    if (context.Creator is null)
    {
      return (
        ScriptRunResultStatus.Unauthorized,
        context.CreatorUnavailableReason,
        null);
    }

    using var scope = _scopeFactory.CreateScope();
    var serviceProvider = scope.ServiceProvider;

    var deviceAuthorization = serviceProvider.GetRequiredService<IDeviceAuthorizationService>();
    var dispatcher = serviceProvider.GetRequiredService<IDevicePwshDispatcher>();

    var decision = await deviceAuthorization.EvaluateScriptExecute(
      context.Creator,
      device,
      "script-schedule",
      cancellationToken);

    if (!decision.Allowed)
    {
      // The evaluation's denial reason names permission sources and scopes, which belong in the
      // server log rather than in a result row that schedule-read alone can display.
      _logger.LogInformation(
        "Schedule run on device {DeviceId} was denied: {Reason}",
        device.Id,
        decision.DenialReason);

      return (
        ScriptRunResultStatus.Unauthorized,
        "The schedule's creator does not have permission to run commands on this device.",
        null);
    }

    // Checked here as well as before dispatch so no dispatch path can reach a schedule whose script
    // disappeared between the two.
    if (context.ScriptContent is not { } scriptContent)
    {
      return (
        ScriptRunResultStatus.Failed,
        "The script the schedule points at no longer exists.",
        null);
    }

    // The dispatcher reads the device again here rather than taking the row this run loaded at the
    // start. A device that reconnected during a long run has to be reached on its current connection.
    var outcome = await dispatcher.ExecuteWithoutAuthorization(
      device.Id,
      scriptContent,
      context.TimeoutSeconds,
      cancellationToken,
      context.TenantId);

    if (outcome is not { Succeeded: true, Value: { } payload })
    {
      return (MapFailure(outcome.Failure), outcome.Reason, null);
    }

    var status = payload.TimedOut ?
      ScriptRunResultStatus.TimedOut :
      payload.ExitCode == 0 ?
        ScriptRunResultStatus.Succeeded :
        ScriptRunResultStatus.Failed;

    return (status, null, payload);
  }

  private async Task<ScriptRun?> FinalizeRun(
    Guid scheduleId,
    Guid runId,
    string claimedBy,
    long claimToken,
    ScriptRunStatus status,
    CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var finishedAt = _timeProvider.GetUtcNow();

    await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.Id == runId)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.Status, status)
          .SetProperty(x => x.FinishedAt, finishedAt),
        cancellationToken);

    // Guarded on the claim so a node that fell behind cannot release a lease another node now holds.
    await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(x => x.Id == scheduleId && x.ClaimedBy == claimedBy && x.ClaimToken == claimToken)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.ClaimedBy, (string?)null)
          .SetProperty(x => x.ClaimExpiresAt, (DateTimeOffset?)null),
        cancellationToken);

    return await db.ScriptRuns
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == runId, cancellationToken);
  }

  private async Task<ScriptScheduleContext> LoadContext(
    AppDb db,
    ScriptSchedule schedule,
    List<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    var scriptContent = await db.ScriptDefinitions
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == schedule.ScriptId && x.TenantId == schedule.TenantId)
      .Select(x => x.Content)
      .FirstOrDefaultAsync(cancellationToken);

    var (creator, creatorUnavailableReason) = await LoadCreator(db, schedule, cancellationToken);

    var devices = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.DeviceGroupMembers)
      .Where(x => x.TenantId == schedule.TenantId && deviceIds.Contains(x.Id))
      .OrderBy(x => x.Name)
      .ToListAsync(cancellationToken);

    return new ScriptScheduleContext(
      schedule.TenantId,
      schedule.TimeoutSeconds,
      scriptContent,
      creator,
      creatorUnavailableReason,
      devices);
  }

  private async Task<(AppUser? Creator, string? UnavailableReason)> LoadCreator(
    AppDb db,
    ScriptSchedule schedule,
    CancellationToken cancellationToken)
  {
    var creator = await db.Users
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == schedule.CreatedById, cancellationToken);

    if (creator is null)
    {
      _logger.LogWarning(
        "Schedule {ScheduleId} was created by {UserId}, who no longer exists. No device is reached.",
        schedule.Id,
        schedule.CreatedById);
      await DisableOrphanedSchedule(db, schedule, cancellationToken);
      return (null, "The schedule's creator no longer exists.");
    }

    // Permission assignments are keyed by principal id and survive the user's deletion, so a creator
    // that has gone missing would otherwise keep a schedule running on a grant nobody can revoke
    // through the UI. A creator that moved tenants is treated the same way.
    if (creator.TenantId != schedule.TenantId)
    {
      _logger.LogWarning(
        "Schedule {ScheduleId} belongs to tenant {TenantId}, but its creator {UserId} is in {CreatorTenantId}.",
        schedule.Id,
        schedule.TenantId,
        creator.Id,
        creator.TenantId);
      await DisableOrphanedSchedule(db, schedule, cancellationToken);
      return (null, "The schedule's creator no longer reaches this tenant.");
    }

    // Identity owns what locked out means, including LockoutEnabled. Reading LockoutEnd directly here
    // would stop a schedule for a user the interactive paths still let through.
    using var scope = _scopeFactory.CreateScope();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    if (await userManager.IsLockedOutAsync(creator))
    {
      _logger.LogWarning(
        "Schedule {ScheduleId} is stopped because its creator {UserId} is locked out.",
        schedule.Id,
        creator.Id);
      return (null, "The schedule's creator is locked out.");
    }

    return (creator, null);
  }

  private async Task RecordResult(
    ScriptRun run,
    ScriptScheduleContext context,
    Device device,
    CancellationToken cancellationToken)
  {
    var startedAt = _timeProvider.GetUtcNow();

    var (status, reason, payload) = await EvaluateAndDispatch(
      context,
      device,
      cancellationToken);

    var finishedAt = _timeProvider.GetUtcNow();

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    // A redelivered dispatch has to land on the row it belongs to instead of adding a second result
    // for the same device, which the unique (RunId, DeviceId) index would reject anyway.
    var result = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.RunId == run.Id && x.DeviceId == device.Id, cancellationToken);

    var isNewResult = result is null;

    if (result is null)
    {
      result = new ScriptRunResult
      {
        TenantId = context.TenantId,
        RunId = run.Id,
        DeviceId = device.Id,
        DeviceName = device.Name,
        StartedAt = startedAt,
      };

      db.ScriptRunResults.Add(result);
    }

    result.Status = status;
    result.Reason = reason;
    result.FinishedAt = finishedAt;
    result.ExitCode = payload?.ExitCode;
    result.Stdout = payload?.Stdout;
    result.StdoutTruncated = payload?.StdoutTruncated ?? false;
    result.Stderr = payload?.Stderr;
    result.StderrTruncated = payload?.StderrTruncated ?? false;
    result.TimedOut = payload?.TimedOut ?? status == ScriptRunResultStatus.TimedOut;

    await db.SaveChangesAsync(cancellationToken);

    // Only a newly inserted row moves the counters, so a redelivered dispatch cannot count the same
    // device twice and push the totals past TotalTargets.
    if (!isNewResult)
    {
      return;
    }

    var (completedDelta, failedDelta, skippedDelta) = status switch
    {
      ScriptRunResultStatus.Succeeded => (1, 0, 0),
      ScriptRunResultStatus.Failed or ScriptRunResultStatus.TimedOut or ScriptRunResultStatus.Unexpected => (0, 1, 0),
      _ => (0, 0, 1),
    };

    await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.Id == run.Id)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.CompletedCount, x => x.CompletedCount + completedDelta)
          .SetProperty(x => x.FailedCount, x => x.FailedCount + failedDelta)
          .SetProperty(x => x.SkippedCount, x => x.SkippedCount + skippedDelta),
        cancellationToken);
  }

  /// <summary>
  /// Extends the lease for one more period, but only while this instance still holds it. Returning
  /// false means somebody else owns the schedule now, so the caller must stop dispatching.
  /// </summary>
  /// <remarks>
  /// Guarded on the holder and the token rather than on the expiry, so a node that paused past its lease
  /// can heal its own claim but can never extend one another instance already took. A competing claim
  /// and this renewal serialize on the row, and whichever lands first is the one that stands.
  /// </remarks>
  private async Task<bool> RenewClaim(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var rows = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(x => x.Id == scheduleId && x.ClaimedBy == claimedBy && x.ClaimToken == claimToken)
      .ExecuteUpdateAsync(
        setters => setters.SetProperty(
          x => x.ClaimExpiresAt,
          _timeProvider.GetUtcNow().Add(ScriptSchedule.LeaseDuration)),
        cancellationToken);

    return rows == 1;
  }

  private async Task TryFinalize(
    Guid scheduleId,
    Guid runId,
    string claimedBy,
    long claimToken,
    ScriptRunStatus status)
  {
    try
    {
      // The caller's token may already be cancelled, and the cleanup still has to land. If it
      // cannot, the sweep reconciles the run once the claim is gone.
      await FinalizeRun(scheduleId, runId, claimedBy, claimToken, status, CancellationToken.None);
    }
    catch (Exception ex)
    {
      _logger.LogError(
        ex,
        "Unable to finalize run {RunId} for schedule {ScheduleId} after dispatch failed.",
        runId,
        scheduleId);
    }
  }

  private sealed record ScriptScheduleContext(
    Guid TenantId,
    int TimeoutSeconds,
    string? ScriptContent,
    AppUser? Creator,
    string? CreatorUnavailableReason,
    List<Device> Devices);
}
