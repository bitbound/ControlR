using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using ControlR.Web.Server.Services.Scripts;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Hands the calling device the script runs still waiting on it, so a reconnect repairs missed dispatches
/// without the server re-sending. The caller proves it is the device by signing, and the schedule
/// creator's device permission is re-checked here before a run is handed over.
/// </summary>
[Route(HttpConstants.Agent.ScriptDispatchesEndpoint)]
[ApiController]
[AgentSignatureAuthorize]
[EndpointGroupName(OpenApiConstants.InternalGroupName)]
public class AgentScriptDispatchesController(
  IDbContextFactory<AppDb> dbContextFactory,
  IServiceScopeFactory scopeFactory,
  TimeProvider timeProvider,
  ILogger<AgentScriptDispatchesController> logger) : ControllerBase
{
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<AgentScriptDispatchesController> _logger = logger;
  private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
  private readonly TimeProvider _timeProvider = timeProvider;

  [HttpGet]
  [ProducesResponseType<ScriptDispatchesResponseDto>(StatusCodes.Status200OK)]
  public async Task<ActionResult<ScriptDispatchesResponseDto>> Get(CancellationToken cancellationToken)
  {
    if (!User.TryGetTenantId(out var tenantId) || !User.TryGetPrincipalId(out var deviceId))
    {
      return Unauthorized();
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var now = _timeProvider.GetUtcNow();

    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.DeviceId == deviceId && x.TenantId == tenantId &&
        (x.Status == ScriptRunResultStatus.Created || x.Status == ScriptRunResultStatus.Dispatched) &&
        x.Deadline > now)
      .OrderBy(x => x.StartedAt)
      .Include(x => x.Run!)
        .ThenInclude(run => run!.Schedule!)
      .ToListAsync(cancellationToken);

    var device = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.DeviceGroupMembers)
      .Include(x => x.Customer)
      .FirstOrDefaultAsync(x => x.Id == deviceId && x.TenantId == tenantId, cancellationToken);

    if (rows.Count == 0 || device is null)
    {
      return Ok(new ScriptDispatchesResponseDto([]));
    }

    using var scope = _scopeFactory.CreateScope();
    var deviceAuthorization = scope.ServiceProvider.GetRequiredService<IDeviceAuthorizationService>();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var dispatches = new List<ScriptDispatchRequestDto>();

    foreach (var (schedule, scheduleRows) in GroupBySchedule(rows))
    {
      var denial = await AuthorizeCreator(db, schedule, device, deviceAuthorization, userManager, cancellationToken);
      if (denial is not null)
      {
        _logger.LogInformation("Pull on device {DeviceId} denied schedule {ScheduleId}: {Reason}", deviceId, schedule.Id, denial);
        await CloseRows(db, scheduleRows, ScriptRunResultStatus.Unauthorized, denial, now, cancellationToken);
        continue;
      }

      // The run's own script, so a schedule repoint after the fire cannot redirect the pending run.
      var scriptIds = scheduleRows
        .Select(x => x.Run?.ScriptId)
        .OfType<Guid>()
        .Distinct()
        .ToArray();

      var scripts = await db.ScriptDefinitions
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => scriptIds.Contains(x.Id) && x.TenantId == schedule.TenantId)
        .Select(x => new { x.Id, x.Content, x.TimeoutSeconds })
        .ToDictionaryAsync(x => x.Id, cancellationToken);

      foreach (var row in scheduleRows)
      {
        if (row.Run?.ScriptId is not { } scriptId || !scripts.TryGetValue(scriptId, out var script))
        {
          // Leave the row waiting rather than closing it: a push may already have handed this run to the
          // device, and its report must still be able to land.
          continue;
        }

        // The deadline is the dispatch cutoff plus upload grace; the agent may only start before the
        // cutoff, so subtract the grace. A negative cutoff makes the agent report Expired without running.
        var cutoff = (row.Deadline ?? now) - ScriptScheduleRunner.UploadGrace - now;
        dispatches.Add(new ScriptDispatchRequestDto(
          row.RunId,
          schedule.Id,
          script.Content,
          TimeSpan.FromSeconds(script.TimeoutSeconds),
          cutoff));
      }
    }

    return Ok(new ScriptDispatchesResponseDto(dispatches));
  }

  private static IEnumerable<(ScriptSchedule Schedule, List<ScriptRunResult> Rows)> GroupBySchedule(
    List<ScriptRunResult> rows)
  {
    var schedules = new Dictionary<Guid, ScriptSchedule>();
    var groups = new Dictionary<Guid, List<ScriptRunResult>>();

    foreach (var row in rows)
    {
      var schedule = row.Run?.Schedule;
      if (schedule is null)
      {
        continue;
      }

      if (!groups.TryGetValue(schedule.Id, out var group))
      {
        group = [];
        groups[schedule.Id] = group;
        schedules[schedule.Id] = schedule;
      }

      group.Add(row);
    }

    return groups.Select(pair => (schedules[pair.Key], pair.Value));
  }

  private async Task<string?> AuthorizeCreator(
    AppDb db,
    ScriptSchedule schedule,
    Device device,
    IDeviceAuthorizationService deviceAuthorization,
    UserManager<AppUser> userManager,
    CancellationToken cancellationToken)
  {
    var creator = await db.Users
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == schedule.CreatedById, cancellationToken);

    if (creator is null)
    {
      return "The schedule's creator no longer exists.";
    }

    if (creator.TenantId != schedule.TenantId)
    {
      return "The schedule's creator no longer reaches this tenant.";
    }

    if (await userManager.IsLockedOutAsync(creator))
    {
      return "The schedule's creator is locked out.";
    }

    var decisions = await deviceAuthorization.EvaluateScriptExecuteBatch(creator, [device], cancellationToken);
    return decisions[device.Id].Allowed
      ? null
      : "The schedule's creator does not have permission to run commands on this device.";
  }

  private async Task CloseRows(
    AppDb db,
    List<ScriptRunResult> rows,
    ScriptRunResultStatus status,
    string reason,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    var ids = rows.Select(x => x.Id).ToArray();

    await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => ids.Contains(x.Id) &&
        (x.Status == ScriptRunResultStatus.Created || x.Status == ScriptRunResultStatus.Dispatched))
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.Status, status)
            .SetProperty(x => x.Reason, reason)
            .SetProperty(x => x.FinishedAt, now),
          cancellationToken),
        entity =>
        {
          entity.Status = status;
          entity.Reason = reason;
          entity.FinishedAt = now;
        },
        cancellationToken);
  }
}
