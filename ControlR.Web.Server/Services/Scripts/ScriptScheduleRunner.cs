using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;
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
  Task<ScriptRun?> RunAsync(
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
  private readonly TimeProvider _timeProvider = timeProvider;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;

  /// <inheritdoc/>
  public async Task<ScriptRun?> RunAsync(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    CancellationToken cancellationToken)
  {
    ScriptRun run;
    ScriptScheduleContext context;

    await using (var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
    {
      var schedule = await db.ScriptSchedules
        .IgnoreQueryFilters()
        .Include(x => x.Targets)
        .FirstOrDefaultAsync(
          x => x.Id == scheduleId && x.ClaimedBy == claimedBy && x.ClaimToken == claimToken,
          cancellationToken);

      if (schedule is null)
      {
        return null;
      }

      var deviceIds = await _targetResolver.ResolveDeviceIds(db, schedule, cancellationToken);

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

      // Persisted before anything is dispatched. If this process dies mid-run the row is left in
      // progress, which is a reportable gap rather than a run that never happened.
      await db.SaveChangesAsync(cancellationToken);

      context = await LoadContext(db, schedule, deviceIds, cancellationToken);
    }

    if (run.TotalTargets == 0)
    {
      return await FinalizeAsync(scheduleId, run.Id, claimedBy, claimToken, ScriptRunStatus.Completed, cancellationToken);
    }

    if (context.ScriptContent is null)
    {
      _logger.LogWarning(
        "Schedule {ScheduleId} points at script {ScriptId}, which no longer exists. Marking the run failed.",
        scheduleId,
        run.ScheduleId);

      return await FinalizeAsync(scheduleId, run.Id, claimedBy, claimToken, ScriptRunStatus.Failed, cancellationToken);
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

        if (!await HoldsClaimAsync(scheduleId, claimedBy, claimToken, deviceToken))
        {
          // Another instance reclaimed this schedule after its lease lapsed. Writing more results
          // would describe a run nobody is tracking anymore.
          Volatile.Write(ref lostClaim, true);
          return;
        }

        await RecordResultAsync(run, context, device, deviceToken);
      });

    var status = Volatile.Read(ref lostClaim) ?
      ScriptRunStatus.Canceled :
      await DecideStatusAsync(run.Id, cancellationToken);

    return await FinalizeAsync(scheduleId, run.Id, claimedBy, claimToken, status, cancellationToken);
  }

  private static ScriptRunResultStatus MapFailure(DeviceOperationFailure failure) =>
    failure switch
    {
      DeviceOperationFailure.DeviceNotFound => ScriptRunResultStatus.DeviceNotFound,
      DeviceOperationFailure.Forbidden => ScriptRunResultStatus.Unauthorized,
      DeviceOperationFailure.DeviceOffline => ScriptRunResultStatus.DeviceOffline,
      DeviceOperationFailure.Cancelled => ScriptRunResultStatus.TimedOut,
      DeviceOperationFailure.RemoteFailure => ScriptRunResultStatus.Failed,
      DeviceOperationFailure.NoResponse => ScriptRunResultStatus.NoResponse,
      _ => ScriptRunResultStatus.Unexpected,
    };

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

    var creator = await LoadCreator(db, schedule, cancellationToken);

    var devices = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.TenantId == schedule.TenantId && deviceIds.Contains(x.Id))
      .ToListAsync(cancellationToken);

    return new ScriptScheduleContext(
      schedule.TenantId,
      schedule.TimeoutSeconds,
      scriptContent,
      creator,
      devices);
  }

  private async Task<AppUser?> LoadCreator(AppDb db, ScriptSchedule schedule, CancellationToken cancellationToken)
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
      return null;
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
      return null;
    }

    if (creator.LockoutEnd is { } lockoutEnd && lockoutEnd > _timeProvider.GetUtcNow().UtcDateTime)
    {
      _logger.LogWarning(
        "Schedule {ScheduleId} is stopped because its creator {UserId} is locked out.",
        schedule.Id,
        creator.Id);
      return null;
    }

    return creator;
  }

  private async Task<ScriptRun?> FinalizeAsync(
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

  private async Task<bool> HoldsClaimAsync(
    Guid scheduleId,
    string claimedBy,
    long claimToken,
    CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    return await db.ScriptSchedules
      .IgnoreQueryFilters()
      .AnyAsync(
        x => x.Id == scheduleId && x.ClaimedBy == claimedBy && x.ClaimToken == claimToken,
        cancellationToken);
  }

  private async Task<ScriptRunStatus> DecideStatusAsync(Guid runId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var counters = await db.ScriptRuns
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == runId)
      .Select(x => new { x.CompletedCount, x.FailedCount })
      .FirstOrDefaultAsync(cancellationToken);

    if (counters is null || counters.FailedCount == 0)
    {
      return ScriptRunStatus.Completed;
    }

    return counters.CompletedCount > 0 ?
      ScriptRunStatus.PartiallyCompleted :
      ScriptRunStatus.Failed;
  }

  private async Task RecordResultAsync(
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

    if (result is null)
    {
      result = new ScriptRunResult
      {
        TenantId = context.TenantId,
        RunId = run.Id,
        DeviceId = device.Id,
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

  private async Task<(ScriptRunResultStatus Status, string? Reason, PwshExecuteResponseDto? Payload)> EvaluateAndDispatch(
    ScriptScheduleContext context,
    Device device,
    CancellationToken cancellationToken)
  {
    if (context.Creator is null)
    {
      return (
        ScriptRunResultStatus.Unauthorized,
        "The schedule's creator no longer reaches this tenant.",
        null);
    }

    using var scope = _scopeFactory.CreateScope();
    var serviceProvider = scope.ServiceProvider;

    var permissionEvaluator = serviceProvider.GetRequiredService<IPermissionEvaluator>();
    var resourceFactory = serviceProvider.GetRequiredService<IResourceDescriptorFactory>();
    var dispatcher = serviceProvider.GetRequiredService<IDevicePwshDispatcher>();

    var principal = new PrincipalDescriptor(
      PrincipalType: PrincipalType.User,
      PrincipalId: context.Creator.Id,
      TenantId: context.Creator.TenantId,
      AuthMethod: "script-schedule");

    var resource = await resourceFactory.CreateDevice(device, cancellationToken);

    var decision = await permissionEvaluator.Evaluate(
      principal,
      PermissionNames.DeviceTerminalUse,
      resource,
      cancellationToken);

    if (!decision.Allowed)
    {
      return (ScriptRunResultStatus.Unauthorized, decision.DenialReason, null);
    }

    var outcome = await dispatcher.ExecuteAuthorized(
      device.Id,
      context.ScriptContent!,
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

  private sealed record ScriptScheduleContext(
    Guid TenantId,
    int TimeoutSeconds,
    string? ScriptContent,
    AppUser? Creator,
    List<Device> Devices);
}
