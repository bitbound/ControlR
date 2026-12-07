using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Services.AgentInstaller;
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
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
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

    if (rows.Count == 0)
    {
      return Ok(new ScriptDispatchesResponseDto([]));
    }

    var device = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.DeviceGroupMembers)
      .Include(x => x.Customer)
      .FirstOrDefaultAsync(x => x.Id == deviceId && x.TenantId == tenantId, cancellationToken);

    if (device is null)
    {
      return Ok(new ScriptDispatchesResponseDto([]));
    }

    // The hub handshake refuses a device whose installer key was revoked under a blocking rule
    // (Uninstalls or RevokeBlocksAuth), so the pull refuses the same device and closes its rows.
    if (device.AgentInstallerKeyId is { } revokedCheckId &&
      await db.AgentInstallerKeys
        .IgnoreQueryFilters()
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == revokedCheckId, cancellationToken) is { } installerKey &&
      installerKey.RevokedAt is not null &&
      (InstallerKeyRevocationPolicy.Uninstalls(installerKey) || installerKey.RevokeBlocksAuth))
    {
      _logger.LogInformation(
        "Pull on device {DeviceId} denied: installer key {KeyId} is revoked.",
        deviceId,
        installerKey.Id);
      await CloseRows(
        db,
        rows,
        ScriptRunResultStatus.Unauthorized,
        InstallerKeyRevocationPolicy.RevocationMessage,
        now,
        cancellationToken);
      return Ok(new ScriptDispatchesResponseDto([]));
    }

    using var scope = _scopeFactory.CreateScope();
    var deviceAuthorization = scope.ServiceProvider.GetRequiredService<IDeviceAuthorizationService>();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    var served = new List<(ScriptRunResult Row, Guid ScheduleId, string Content, int TimeoutSeconds)>();
    var creatorDenials = new Dictionary<Guid, CreatorDenial?>();

    foreach (var (schedule, scheduleRows) in GroupBySchedule(rows))
    {
      // Each creator check reads the database and Identity, and a device's schedules share few creators.
      if (!creatorDenials.TryGetValue(schedule.CreatedById, out var denial))
      {
        denial = await AuthorizeCreator(db, schedule, device, deviceAuthorization, userManager, cancellationToken);
        creatorDenials[schedule.CreatedById] = denial;
      }

      if (denial is not null)
      {
        _logger.LogInformation(
          "Pull on device {DeviceId} denied schedule {ScheduleId}: {Reason} {Diagnostic}",
          deviceId,
          schedule.Id,
          denial.Reason,
          denial.Diagnostic);
        await CloseRows(db, scheduleRows, ScriptRunResultStatus.Unauthorized, denial.Reason, now, cancellationToken);
        continue;
      }

      foreach (var row in scheduleRows)
      {
        // A run without text had no script when it fired, so none of its rows is waiting. A run whose
        // ScriptId was nulled had its script deleted after it fired, and its rows stop like any delete.
        if (row.Run is not { ScriptId: not null, ScriptContent: { } content, TimeoutSeconds: { } timeoutSeconds })
        {
          if (row.Run is { ScriptId: null })
          {
            await CloseRows(
              db,
              [row],
              ScriptRunResultStatus.Cancelled,
              ScriptsController.ScriptDeletedReason,
              now,
              cancellationToken);
          }

          continue;
        }

        served.Add((row, schedule.Id, content, timeoutSeconds));
      }
    }

    if (served.Count == 0)
    {
      return Ok(new ScriptDispatchesResponseDto([]));
    }

    // A script delete may have cancelled rows or nulled the run's ScriptId while the creators were
    // being authorized, and either stops the handover.
    var servedIds = served.Select(x => x.Row.Id).ToArray();
    var waitingIds = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => servedIds.Contains(x.Id) &&
        x.Run!.ScriptId != null &&
        (x.Status == ScriptRunResultStatus.Created || x.Status == ScriptRunResultStatus.Dispatched))
      .Select(x => x.Id)
      .ToListAsync(cancellationToken);
    var waiting = waitingIds.ToHashSet();

    var dispatches = new List<ScriptDispatchRequestDto>(waiting.Count);

    // A fresh clock reading: the agent stamps the cutoff duration on its own clock at receive time,
    // so a reading taken before the reads and creator authorizations would pad the agent's start
    // deadline by everything this request cost.
    var servedAt = _timeProvider.GetUtcNow();

    foreach (var (row, scheduleId, content, timeoutSeconds) in served)
    {
      if (!waiting.Contains(row.Id))
      {
        continue;
      }

      // The deadline is the dispatch cutoff plus upload grace. The agent may only start before the
      // cutoff, so subtract the grace. A negative cutoff makes the agent report Expired without running.
      var cutoff = (row.Deadline ?? servedAt) - ScriptScheduleRunner.UploadGrace - servedAt;
      dispatches.Add(new ScriptDispatchRequestDto(
        row.RunId,
        scheduleId,
        content,
        TimeSpan.FromSeconds(timeoutSeconds),
        cutoff));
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

  private async Task<CreatorDenial?> AuthorizeCreator(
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

    return creator switch
    {
      null => new CreatorDenial("The schedule's creator no longer exists.", null),
      _ when creator.TenantId != schedule.TenantId => new CreatorDenial("The schedule's creator no longer reaches this tenant.", null),
      _ when await userManager.IsLockedOutAsync(creator) => new CreatorDenial("The schedule's creator is locked out.", null),
      _ => await EvaluateDevicePermission(creator),
    };

    async Task<CreatorDenial?> EvaluateDevicePermission(AppUser creator)
    {
      var decision = (await deviceAuthorization.EvaluateScriptExecuteBatch(creator, [device], cancellationToken))[device.Id];
      if (decision.Allowed)
      {
        return null;
      }

      // The row carries the user-facing sentence only. The evaluator's reason is the log diagnostic.
      return new CreatorDenial(
        "The schedule's creator does not have permission to run commands on this device.",
        decision.DenialReason);
    }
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

  private sealed record CreatorDenial(string Reason, string? Diagnostic);
}
