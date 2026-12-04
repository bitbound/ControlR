using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Dispatches one schedule: resolves its targets, re-checks that the identity stored on the schedule
/// still reaches each device, writes a row per device, and pushes the script. It does not wait for a
/// result. The API controller writes those, and the tick expires whatever never arrives.
/// </summary>
public interface IScriptScheduleRunner
{
  Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken);

  /// <summary>
  /// Dispatches one schedule to a single device that just came online. Shares the whole path with
  /// <see cref="Run"/>, so a catch-up run is recorded and authorized the same way as a scheduled one.
  /// </summary>
  Task RunForDevice(Guid scheduleId, Guid deviceId, CancellationToken cancellationToken);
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
  private const string UndeliveredReason = "The dispatch was never delivered to the device.";

  /// <summary>
  /// Added to the dispatch cutoff to form the row's deadline, covering the upload and the clock skew the
  /// signature path tolerates. The pull subtracts it to recover the dispatch cutoff.
  /// </summary>
  internal static readonly TimeSpan UploadGrace = TimeSpan.FromMinutes(5);

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<ScriptScheduleRunner> _logger = logger;
  private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var schedule = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Include(x => x.Targets)
      .FirstOrDefaultAsync(x => x.Id == scheduleId, cancellationToken);

    if (schedule is null)
    {
      return null;
    }

    var deviceIds = await _targetResolver.ResolveDeviceIds(
      db,
      schedule.TenantId,
      schedule.Targets,
      schedule.TargetFilterMatchMode,
      cancellationToken);

    if (deviceIds.Count == 0)
    {
      // Every target was lost since the schedule was saved. The run is still recorded, and with no
      // device rows it reads as failed rather than as a green run that reached nothing.
      _logger.LogWarning("Schedule {ScheduleId} resolved to no devices.", scheduleId);
    }

    return await Dispatch(db, schedule, deviceIds, cancellationToken);
  }

  public async Task RunForDevice(Guid scheduleId, Guid deviceId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var schedule = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.Id == scheduleId, cancellationToken);

    if (schedule is null)
    {
      return;
    }

    // Catch-up read this device's last result before it got here, and the scheduled tick can claim the
    // same window in between, so the waiting rows are read again here. Closing the remaining gap needs a
    // filtered unique index on the schedule and device pair for non-terminal statuses.
    var alreadyWaiting = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .AnyAsync(
        x => x.Run!.ScheduleId == scheduleId &&
          x.TenantId == schedule.TenantId &&
          x.DeviceId == deviceId &&
          (x.Status == ScriptRunResultStatus.Pending || x.Status == ScriptRunResultStatus.Dispatched),
        cancellationToken);

    if (alreadyWaiting)
    {
      return;
    }

    await Dispatch(db, schedule, [deviceId], cancellationToken);
  }

  private async Task<List<ScriptRunResult>> BuildResultRows(
    ScriptScheduleContext context,
    CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();
    var rows = new List<ScriptRunResult>();

    using var scope = _scopeFactory.CreateScope();
    var deviceAuthorization = scope.ServiceProvider.GetRequiredService<IDeviceAuthorizationService>();

    // One batch for the whole device list. The creator is the same principal for every device, so a
    // per-device call reloaded its assignments and groups once per device.
    IReadOnlyDictionary<Guid, PermissionEvaluationResult> decisions =
      context.Creator is not null && context.Script is not null
        ? await deviceAuthorization.EvaluateScriptExecuteBatch(
            context.Creator, context.Devices, cancellationToken)
        : new Dictionary<Guid, PermissionEvaluationResult>();

    foreach (var device in context.Devices)
    {
      var row = new ScriptRunResult
      {
        TenantId = context.TenantId,
        Alias = device.Alias,
        CustomerName = device.Customer?.Name ?? string.Empty,
        DeviceId = device.Id,
        DeviceName = device.Name,
        StartedAt = now,
      };

      if (context.Creator is null)
      {
        row.Status = ScriptRunResultStatus.Unauthorized;
        row.Reason = context.CreatorUnavailableReason;
      }
      else if (context.Script is null)
      {
        row.Status = ScriptRunResultStatus.Failed;
        row.Reason = "The script the schedule points at no longer exists.";
      }
      else if (!decisions[device.Id].Allowed)
      {
        _logger.LogInformation(
          "Schedule run on device {DeviceId} was denied: {Reason}",
          device.Id,
          decisions[device.Id].DenialReason);
        row.Status = ScriptRunResultStatus.Unauthorized;
        row.Reason = "The schedule's creator does not have permission to run commands on this device.";
      }
      else if (context.StillRunningDeviceIds.Contains(device.Id))
      {
        row.Status = ScriptRunResultStatus.StillRunning;
        row.Reason = "The device is still running this schedule's previous window.";
      }
      else if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
      {
        row.Status = ScriptRunResultStatus.DeviceOffline;
      }
      else
      {
        row.Status = ScriptRunResultStatus.Pending;
        row.Deadline = context.CutoffAt.Add(UploadGrace);
      }

      // A device that will not be dispatched is already finished. Only a dispatched row waits.
      if (row.Status != ScriptRunResultStatus.Pending)
      {
        row.FinishedAt = now;
      }

      rows.Add(row);
    }

    return rows;
  }

  /// <summary>
  /// Turns off a schedule whose creator is gone for good, so it stops recording one Unauthorized row per
  /// interval. A lockout is not treated this way, since it can end.
  /// </summary>
  private async Task DisableOrphanedSchedule(
    AppDb db,
    ScriptSchedule schedule,
    CancellationToken cancellationToken)
  {
    await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Where(x => x.Id == schedule.Id)
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.IsEnabled, false)
            .SetProperty(x => x.NextRunAt, (DateTimeOffset?)null),
          cancellationToken),
        entity =>
        {
          entity.IsEnabled = false;
          entity.NextRunAt = null;
        },
        cancellationToken);
  }

  private async Task<ScriptRun?> Dispatch(
    AppDb db,
    ScriptSchedule schedule,
    List<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    var context = await LoadContext(db, schedule, deviceIds, cancellationToken);
    var rows = await BuildResultRows(context, cancellationToken);

    // Devices were named but none loaded, so there is no run to record. A schedule that resolved to no
    // devices at all still gets its empty run, which reads as failed rather than as a green run.
    if (rows.Count == 0 && deviceIds.Count > 0)
    {
      _logger.LogWarning(
        "Schedule {ScheduleId} named {Count} devices, none of which loaded.", schedule.Id, deviceIds.Count);
      return null;
    }

    var run = new ScriptRun
    {
      TenantId = schedule.TenantId,
      ScheduleId = schedule.Id,
      StartedAt = _timeProvider.GetUtcNow(),
    };

    foreach (var row in rows)
    {
      row.Run = run;
    }

    // The run and its device rows land in one save, so a run always has its rows.
    db.ScriptRuns.Add(run);
    db.ScriptRunResults.AddRange(rows);
    await db.SaveChangesAsync(cancellationToken);

    await PushDispatches(db, run.Id, context, rows, cancellationToken);

    return run;
  }

  /// <summary>
  /// The instant a dispatch stops being worth running. The next scheduled window bounds it when that
  /// window is still ahead, so a script that outlives its interval is cut off rather than overlapping the
  /// next run. Only the author's timeout bounds it otherwise, because a blocked schedule keeps its window
  /// in the past and a negative duration would tell the agent the script never needed running.
  /// </summary>
  private DateTimeOffset GetCutoffAt(ScriptSchedule schedule, ScriptScheduleScript? script)
  {
    var now = _timeProvider.GetUtcNow();

    if (script is not { } value)
    {
      return now;
    }

    var byTimeout = now.AddSeconds(value.TimeoutSeconds);
    return schedule.NextRunAt is { } next && next > now && next < byTimeout ? next : byTimeout;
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

    // The customer travels with the device because the result row copies its name. Without the include
    // the navigation stays null and the row records a blank customer for a device that has one.
    var devices = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.DeviceGroupMembers)
      .Include(x => x.Customer)
      .Where(x => x.TenantId == schedule.TenantId && deviceIds.Contains(x.Id))
      .OrderBy(x => x.Name)
      .ToListAsync(cancellationToken);

    // A script may outlive its interval, so the device is what gets skipped rather than the whole schedule.
    var stillRunning = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        x.TenantId == schedule.TenantId &&
        x.Run!.ScheduleId == schedule.Id &&
        x.DeviceId != null &&
        deviceIds.Contains(x.DeviceId.Value) &&
        (x.Status == ScriptRunResultStatus.Pending || x.Status == ScriptRunResultStatus.Dispatched))
      .Select(x => x.DeviceId!.Value)
      .ToListAsync(cancellationToken);

    return new ScriptScheduleContext(
      schedule.TenantId,
      schedule.Id,
      script,
      creator,
      creatorUnavailableReason,
      devices,
      [.. stillRunning],
      GetCutoffAt(schedule, script));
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

    // Assignments are keyed by principal id and outlive the user, so a creator that vanished or moved
    // tenants would otherwise keep a schedule running on a grant nobody can revoke from the UI.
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

  private async Task PushDispatches(
    AppDb db,
    Guid runId,
    ScriptScheduleContext context,
    List<ScriptRunResult> rows,
    CancellationToken cancellationToken)
  {
    if (context.Script is not { } script)
    {
      return;
    }

    var deviceIds = rows
      .Where(x => x.Status == ScriptRunResultStatus.Pending)
      .Select(x => x.DeviceId)
      .OfType<Guid>()
      .ToList();

    if (deviceIds.Count == 0)
    {
      return;
    }

    // Re-read the live connection ids, so a device that reconnected since the rows were built is reached
    // on its current one.
    var targets = await db.Devices
      .IgnoreQueryFilters()
      .Where(x => x.TenantId == context.TenantId && deviceIds.Contains(x.Id) && x.IsOnline && x.ConnectionId != null)
      .Select(x => new { x.Id, x.ConnectionId })
      .ToListAsync(cancellationToken);

    // Left Pending, a dropped device's row would expire as TimedOut, the one status a catch-up deliberately skips.
    var deliveredDeviceIds = targets.Select(x => x.Id).ToHashSet();
    var undeliveredDeviceIds = deviceIds.Where(x => !deliveredDeviceIds.Contains(x)).ToArray();

    if (undeliveredDeviceIds.Length > 0)
    {
      // One instant for both branches. The relational setter captures it once as a SQL parameter and the
      // fallback would otherwise stamp a fresh one per row, so the two providers would not agree.
      var finishedAt = _timeProvider.GetUtcNow();

      await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x =>
          x.RunId == runId &&
          x.Status == ScriptRunResultStatus.Pending &&
          undeliveredDeviceIds.Contains(x.DeviceId!.Value))
        .ExecuteUpdateCompat(
          db,
          query => query.ExecuteUpdateAsync(
            setters => setters
              .SetProperty(x => x.Status, ScriptRunResultStatus.DeviceOffline)
              .SetProperty(x => x.FinishedAt, finishedAt),
            cancellationToken),
          entity =>
          {
            entity.Status = ScriptRunResultStatus.DeviceOffline;
            entity.FinishedAt = finishedAt;
          },
          cancellationToken);
    }

    // One payload for the whole batch. The agent knows its own device id, and the cutoff travels as a
    // duration so the agent stamps it on its own clock when the message arrives.
    var request = new ScriptDispatchRequestDto(
      runId,
      context.ScheduleId,
      script.Content,
      TimeSpan.FromSeconds(script.TimeoutSeconds),
      context.CutoffAt - _timeProvider.GetUtcNow());

    foreach (var batch in targets.Chunk(DispatchBatchSize))
    {
      var batchDeviceIds = batch.Select(x => x.Id).ToArray();

      try
      {
        var connectionIds = batch.Select(x => x.ConnectionId).OfType<string>().ToArray();
        await _agentHub.Clients.Clients(connectionIds).DispatchScript(request);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        // The push failed, so the device never got the job and a catch-up owes the window. A send that
        // threw partway through its write is the residual this cannot rule out. Guarded, because losing
        // the rest of the batch to a bookkeeping failure is worse than a row the deadline closes instead.
        try
        {
          await db.ScriptRunResults
            .IgnoreQueryFilters()
            .Where(x =>
              x.RunId == runId &&
              x.Status == ScriptRunResultStatus.Pending &&
              batchDeviceIds.Contains(x.DeviceId!.Value))
            .ExecuteUpdateAsync(
              setters => setters
                .SetProperty(x => x.Status, ScriptRunResultStatus.NotDelivered)
                .SetProperty(x => x.FinishedAt, _timeProvider.GetUtcNow())
                .SetProperty(x => x.Reason, UndeliveredReason),
              cancellationToken);
        }
        catch (Exception markEx) when (markEx is not OperationCanceledException)
        {
          _logger.LogWarning(
            markEx,
            "Failed to record an undelivered script batch of {Count} devices.",
            batch.Length);
        }

        _logger.LogWarning(ex, "Failed to dispatch a script batch of {Count} devices.", batch.Length);
        continue;
      }

      try
      {
        // The send completed, so the dispatch reached those connections. This is what lets a reader tell
        // a device the push reached from one it never got to.
        await db.ScriptRunResults
          .IgnoreQueryFilters()
          .Where(x =>
            x.RunId == runId &&
            x.Status == ScriptRunResultStatus.Pending &&
            batchDeviceIds.Contains(x.DeviceId!.Value))
          .ExecuteUpdateCompat(
            db,
            query => query.ExecuteUpdateAsync(
              setters => setters.SetProperty(x => x.Status, ScriptRunResultStatus.Dispatched),
              cancellationToken),
            entity => entity.Status = ScriptRunResultStatus.Dispatched,
            cancellationToken);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        // The rows stay pending, and their deadline ends them as a timeout rather than as undelivered,
        // because a send that landed cannot be told apart from one that did not.
        _logger.LogWarning(ex, "Failed to record a dispatched script batch of {Count} devices.", batch.Length);
      }
    }
  }

  private sealed record ScriptScheduleContext(
    Guid TenantId,
    Guid ScheduleId,
    ScriptScheduleScript? Script,
    AppUser? Creator,
    string? CreatorUnavailableReason,
    List<Device> Devices,
    HashSet<Guid> StillRunningDeviceIds,
    DateTimeOffset CutoffAt);
  private sealed record ScriptScheduleScript(string Content, int TimeoutSeconds);
}
