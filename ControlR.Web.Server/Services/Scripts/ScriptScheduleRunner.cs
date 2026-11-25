using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using Microsoft.AspNetCore.SignalR;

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
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  TimeProvider timeProvider,
  ILogger<ScriptScheduleRunner> logger) : IScriptScheduleRunner
{
  private const int DispatchBatchSize = 256;

  /// <summary>
  /// Added to the script timeout to form the server's deadline. It covers the upload after the agent
  /// stops the script and the clock skew the signature path tolerates, so a skewed agent clock does not
  /// cause a false timeout.
  /// </summary>
  private static readonly TimeSpan _uploadGrace = TimeSpan.FromMinutes(5);

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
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

      if (context.Script is null)
      {
        _logger.LogWarning(
          "Schedule {ScheduleId} points at script {ScriptId}, which no longer exists. Marking the run failed.",
          scheduleId,
          run.ScheduleId);

        return await FinalizeRun(scheduleId, run.Id, claimedBy, claimToken, ScriptRunStatus.Failed, cancellationToken);
      }

      var dispatches = await CreateResultRows(run, context, cancellationToken);

      await PushDispatches(scheduleId, claimedBy, claimToken, run, context, dispatches, cancellationToken);

      // Dispatch is fire-and-forget, so the claim is released now rather than held for the whole run. The
      // run stays in progress until its device rows reach a terminal state through results or the sweep.
      await MarkDispatchCompleted(run.Id, cancellationToken);
      await ReleaseClaim(scheduleId, claimedBy, claimToken, cancellationToken);

      if (dispatches.Count == 0)
      {
        // Every device failed before dispatch, so the run is already terminal and nothing will report back.
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await ScriptRunAggregator.RecomputeRuns(db, [run.Id], _timeProvider.GetUtcNow(), cancellationToken);
      }

      await using var readDb = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
      return await readDb.ScriptRuns
        .IgnoreQueryFilters()
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == run.Id, cancellationToken);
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

  private async Task<List<ScriptDispatch>> CreateResultRows(
    ScriptRun run,
    ScriptScheduleContext context,
    CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();
    var dispatches = new List<ScriptDispatch>();

    using var scope = _scopeFactory.CreateScope();
    var deviceAuthorization = scope.ServiceProvider.GetRequiredService<IDeviceAuthorizationService>();

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var script = context.Script;

    foreach (var device in context.Devices)
    {
      var result = new ScriptRunResult
      {
        TenantId = context.TenantId,
        RunId = run.Id,
        DeviceId = device.Id,
        DeviceName = device.Name,
        StartedAt = now,
      };

      if (context.Creator is null)
      {
        result.Status = ScriptRunResultStatus.Unauthorized;
        result.Reason = context.CreatorUnavailableReason;
      }
      else if (script is null)
      {
        result.Status = ScriptRunResultStatus.Failed;
        result.Reason = "The script the schedule points at no longer exists.";
      }
      else
      {
        var decision = await deviceAuthorization.EvaluateScriptExecute(
          context.Creator, device, "script-schedule", cancellationToken);

        if (!decision.Allowed)
        {
          _logger.LogInformation(
            "Schedule run on device {DeviceId} was denied: {Reason}", device.Id, decision.DenialReason);
          result.Status = ScriptRunResultStatus.Unauthorized;
          result.Reason = "The schedule's creator does not have permission to run commands on this device.";
        }
        else if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
        {
          result.Status = ScriptRunResultStatus.DeviceOffline;
        }
        else
        {
          result.Status = ScriptRunResultStatus.Dispatched;
          result.ExecutionId = ScriptExecutionIds.For(run.Id, device.Id);
          result.Deadline = now.AddSeconds(script.TimeoutSeconds).Add(_uploadGrace);
          dispatches.Add(new ScriptDispatch(device.Id));
        }
      }

      // A device that failed before dispatch is terminal immediately; only a dispatched row waits.
      if (result.Status != ScriptRunResultStatus.Dispatched)
      {
        result.FinishedAt = now;
      }

      db.ScriptRunResults.Add(result);
    }

    await db.SaveChangesAsync(cancellationToken);
    return dispatches;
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
    var script = await db.ScriptDefinitions
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == schedule.ScriptId && x.TenantId == schedule.TenantId)
      .Select(x => new ScriptScheduleScript(x.Content, x.TimeoutSeconds))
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
      script,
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

  private async Task MarkDispatchCompleted(Guid runId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.Id == runId)
      .ExecuteUpdateAsync(
        setters => setters.SetProperty(x => x.DispatchCompleted, true),
        cancellationToken);
  }

  private async Task PushDispatches(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    ScriptRun run,
    ScriptScheduleContext context,
    List<ScriptDispatch> dispatches,
    CancellationToken cancellationToken)
  {
    if (dispatches.Count == 0 || context.Script is not { } script)
    {
      return;
    }

    // One uniform payload goes to the whole batch. Each agent derives its own execution id from the run
    // and its device id, so the push carries no per-device state and a multi-client send can carry it.
    var request = new ScriptDispatchRequestDto(run.Id, script.Content, script.TimeoutSeconds);
    var deviceIds = dispatches.Select(x => x.DeviceId).ToList();

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    // Re-read the live connection ids so a device that reconnected since the rows were created is reached
    // on its current connection rather than a stale one.
    var connectionIds = await db.Devices
      .IgnoreQueryFilters()
      .Where(x => x.TenantId == context.TenantId && deviceIds.Contains(x.Id) && x.IsOnline && x.ConnectionId != null)
      .Select(x => x.ConnectionId!)
      .ToListAsync(cancellationToken);

    foreach (var batch in connectionIds.Chunk(DispatchBatchSize))
    {
      if (!await RenewClaim(scheduleId, claimedBy, claimToken, cancellationToken))
      {
        return;
      }

      try
      {
        await _agentHub.Clients.Clients(batch).DispatchScript(request);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        // A lost push leaves the rows Dispatched; the ack sweep expires them rather than failing the run.
        _logger.LogWarning(ex, "Failed to dispatch a script batch of {Count} devices.", batch.Length);
      }
    }
  }

  private async Task ReleaseClaim(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(x => x.Id == scheduleId && x.ClaimedBy == claimedBy && x.ClaimToken == claimToken)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.ClaimedBy, (string?)null)
          .SetProperty(x => x.ClaimExpiresAt, (DateTimeOffset?)null),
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

  private sealed record ScriptDispatch(Guid DeviceId);
  private sealed record ScriptScheduleContext(
    Guid TenantId,
    ScriptScheduleScript? Script,
    AppUser? Creator,
    string? CreatorUnavailableReason,
    List<Device> Devices);
  private sealed record ScriptScheduleScript(string Content, int TimeoutSeconds);
}
