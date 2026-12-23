using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Fires one claimed schedule: writes a waiting row per target device and pushes the script best-effort.
/// It never re-delivers or infers whether a device ran; the agent pulls on reconnect and reports the
/// outcome.
/// </summary>
public interface IScriptScheduleRunner
{
  Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IScriptScheduleRunner"/>
public sealed class ScriptScheduleRunner(
  IDbContextFactory<AppDb> dbContextFactory,
  IServiceScopeFactory scopeFactory,
  IScriptScheduleTargetResolver targetResolver,
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  TimeProvider timeProvider,
  IAuditLogFactory auditLogFactory,
  ILogger<ScriptScheduleRunner> logger) : IScriptScheduleRunner
{
  private const int DispatchBatchSize = 256;

  /// <summary>
  /// Added to the dispatch cutoff to form the row's deadline, covering the upload and the clock skew the
  /// signature path tolerates. The pull subtracts it to recover the dispatch cutoff.
  /// </summary>
  internal static readonly TimeSpan UploadGrace = TimeSpan.FromMinutes(5);

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly IAuditLogFactory _auditLogFactory = auditLogFactory;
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

    // A script delete nulls the link. A run with no script would record a failed row every interval, so the schedule stops the way an orphaned principal does.
    if (schedule.ScriptId is null)
    {
      _logger.LogWarning("Schedule {ScheduleId} has no script and was disabled.", scheduleId);
      await DisableOrphanedSchedule(db, schedule, cancellationToken);
      return null;
    }

    // A cascade can delete a schedule's last target row. A run with zero results would record a failed run every interval, so the schedule stops the way an orphaned principal does.
    if (schedule.Targets.Count == 0)
    {
      _logger.LogWarning("Schedule {ScheduleId} has no targets left and was disabled.", scheduleId);
      await DisableOrphanedSchedule(db, schedule, cancellationToken);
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
      _logger.LogWarning("Schedule {ScheduleId} resolved to no devices.", scheduleId);
    }

    var context = await LoadContext(db, schedule, deviceIds, cancellationToken);
    var rows = await BuildResultRows(context, cancellationToken);

    // Devices were named but none loaded, so there is no run to record.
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
      ScriptId = schedule.ScriptId,
      ScriptContent = context.Script?.Content,
      TimeoutSeconds = context.Script?.TimeoutSeconds,
      StartedAt = _timeProvider.GetUtcNow(),
    };

    foreach (var row in rows)
    {
      row.Run = run;
    }

    db.ScriptRuns.Add(run);
    db.ScriptRunResults.AddRange(rows);
    await db.SaveChangesAsync(cancellationToken);

    await PushDispatches(db, run.Id, context, rows, cancellationToken);

    return run;
  }

  private async Task<List<ScriptRunResult>> BuildResultRows(
    ScriptScheduleContext context,
    CancellationToken cancellationToken)
  {
    var now = _timeProvider.GetUtcNow();
    var rows = new List<ScriptRunResult>();

    using var scope = _scopeFactory.CreateScope();
    var deviceAuthorizer = scope.ServiceProvider.GetRequiredService<IDeviceAuthorizer>();

    // One batch for the whole device list. The creator is the same principal for every device, so a
    // per-device call reloaded its assignments and groups once per device.
    IReadOnlyDictionary<Guid, PermissionEvaluationResult> decisions =
      context.Creator is not null && context.Script is not null
        ? await deviceAuthorizer.EvaluateScriptExecuteBatch(context.Creator, context.Devices, cancellationToken)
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
      else
      {
        // Every authorized device gets a waiting row, online or not. An offline device pulls it on reconnect.
        row.Status = ScriptRunResultStatus.Created;
        row.Deadline = context.CutoffAt.Add(UploadGrace);
      }

      // A device that will not be dispatched is already finished. Only a waiting row stays open.
      if (row.Status != ScriptRunResultStatus.Created)
      {
        row.FinishedAt = now;
      }

      rows.Add(row);
    }

    return rows;
  }

  /// <summary>
  /// Turns off a schedule that can no longer run, so it stops recording a failed row per interval. A
  /// lockout is not treated this way, since it can end.
  /// </summary>
  private async Task DisableOrphanedSchedule(
    AppDb db,
    ScriptSchedule schedule,
    CancellationToken cancellationToken)
  {
    await db.ExecuteInTransaction(
      async () =>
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

        // A background tick has no HTTP context and no principal, so the entry is attributed to the system.
        db.AuditLogs.Add(_auditLogFactory.Create(
          AuditLogActions.ScriptScheduleAutoDisabled,
          actor: null,
          AuditLogTargetTypes.ScriptSchedule,
          schedule.Id,
          schedule.TenantId));

        await db.SaveChangesAsync(cancellationToken);
      },
      cancellationToken);
  }

  /// <summary>
  /// The instant a dispatch stops being worth running. The next window bounds it when that window is still
  /// ahead, so a script that outlives its interval is cut off rather than overlapping the next run.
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

    return new ScriptScheduleContext(
      schedule.TenantId,
      schedule.Id,
      script,
      creator,
      creatorUnavailableReason,
      devices,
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

    if (!rows.Any(x => x.Status == ScriptRunResultStatus.Created))
    {
      return;
    }

    // The first read bounds the batches; each batch is re-read immediately before its own send. The
    // re-read reaches a device that reconnected since the rows were built on its current connection,
    // and a script delete or a report that lands while earlier batches send still stops a later one.
    var targetIds = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        x.RunId == runId &&
        x.TenantId == context.TenantId &&
        x.Status == ScriptRunResultStatus.Created &&
        x.Run!.ScriptId != null &&
        x.Device!.IsOnline &&
        x.Device.ConnectionId != null)
      .Select(x => x.DeviceId!.Value)
      .ToListAsync(cancellationToken);

    if (targetIds.Count == 0)
    {
      return;
    }

    // One payload for the whole batch. The agent knows its own device id, and the cutoff travels as a
    // duration so the agent stamps it on its own clock when the message arrives.
    var request = new ScriptDispatchRequestDto(
      runId,
      context.ScheduleId,
      script.Content,
      TimeSpan.FromSeconds(script.TimeoutSeconds),
      context.CutoffAt - _timeProvider.GetUtcNow());

    foreach (var idBatch in targetIds.Chunk(DispatchBatchSize))
    {
      var targets = await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x =>
          x.RunId == runId &&
          x.TenantId == context.TenantId &&
          idBatch.Contains(x.DeviceId!.Value) &&
          x.Status == ScriptRunResultStatus.Created &&
          x.Run!.ScriptId != null &&
          x.Device!.IsOnline &&
          x.Device.ConnectionId != null)
        .Select(x => new { DeviceId = x.DeviceId!.Value, x.Device!.ConnectionId })
        .ToListAsync(cancellationToken);

      if (targets.Count == 0)
      {
        continue;
      }

      var batchDeviceIds = targets.Select(x => x.DeviceId).ToArray();

      try
      {
        var connectionIds = targets.Select(x => x.ConnectionId).OfType<string>().ToArray();
        await _agentHub.Clients.Clients(connectionIds).DispatchScript(request);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(ex, "Failed to dispatch a script batch of {Count} devices.", targets.Count);
        continue;
      }

      try
      {
        // The send completed, so record that the server dispatched these rows. Whether the device ran them
        // is for the agent to report.
        await db.ScriptRunResults
          .IgnoreQueryFilters()
          .Where(x =>
            x.RunId == runId &&
            x.Status == ScriptRunResultStatus.Created &&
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
        // The rows stay Created, which the pull and the deadline both still handle.
        _logger.LogWarning(ex, "Failed to record a dispatched script batch of {Count} devices.", targets.Count);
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
    DateTimeOffset CutoffAt);
  private sealed record ScriptScheduleScript(string Content, int TimeoutSeconds);
}
