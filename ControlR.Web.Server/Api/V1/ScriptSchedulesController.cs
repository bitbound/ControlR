using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Libraries.Api.Contracts.FilterSort;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data.Entities.Bases;
using ControlR.Web.Server.Extensions.Dtos.V1;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Scripts;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// A tenant's script schedules. A schedule runs one stored script across a set of devices on an
/// interval, as whoever created it, and every run keeps a row per device so a device that was
/// unreachable is reported instead of missing.
/// </summary>
[Route(HttpConstants.V1.ScriptSchedulesEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class ScriptSchedulesController(
  TimeProvider timeProvider,
  IDeviceAuthorizer deviceAuthorizer,
  IScriptLibraryAccess libraryAccess,
  IScriptScheduleTargetResolver targetResolver,
  IAuditLogFactory auditLogFactory) : ControllerBase
{
  private readonly IAuditLogFactory _auditLogFactory = auditLogFactory;
  private readonly IDeviceAuthorizer _deviceAuthorizer = deviceAuthorizer;
  private readonly IScriptLibraryAccess _libraryAccess = libraryAccess;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;
  private readonly TimeProvider _timeProvider = timeProvider;

  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesWrite)]
  [ProducesResponseType<ScriptScheduleDto>(StatusCodes.Status201Created)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<ActionResult<ScriptScheduleDto>> Create(
    [FromServices] AppDb appDb,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptScheduleCreateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (!User.TryGetUserId(out var createdById))
    {
      return Forbid();
    }

    if (Validate(request.Name, request.RepeatInterval, request.StartAt, request.TimeZoneId, request.WeekDays) is { } validationProblem)
    {
      return validationProblem;
    }

    if (await ScriptExists(appDb, resolvedTenantId, request.ScriptId, cancellationToken) is { } scriptProblem)
    {
      return scriptProblem;
    }

    // A new schedule opens in the editor with nothing selected yet, so it is created as a disabled
    // draft. Update still refuses an empty list, which is what keeps every enabled schedule targeted.
    var targets = request.Targets ?? [];

    if (await ValidateTargets(appDb, resolvedTenantId, targets, cancellationToken, allowEmpty: true) is { } targetsProblem)
    {
      return targetsProblem;
    }

    var targetRows = ToTargets(resolvedTenantId, targets);

    if (await RequireTargetExecuteReach(
      appDb,
      resolvedTenantId,
      targetRows,
      request.TargetFilterMatchMode,
      cancellationToken) is { } reachProblem)
    {
      return reachProblem;
    }

    if (request.IsEnabled && targets.Count == 0)
    {
      return Problem(
        detail: "Add a target before enabling a schedule.",
        title: "Invalid targets",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (await IsNameTaken(appDb, resolvedTenantId, request.Name, null, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    var schedule = new ScriptSchedule
    {
      TenantId = resolvedTenantId,
      Name = request.Name,
      ScriptId = request.ScriptId,
      RepeatInterval = request.RepeatInterval,
      StartAt = request.StartAt,
      TimeZoneId = request.TimeZoneId,
      TargetFilterMatchMode = request.TargetFilterMatchMode,
      WeekDays = request.WeekDays,
      IsEnabled = request.IsEnabled,
      CreatedById = createdById,
      Targets = targetRows,
    };

    schedule.NextRunAt = request.IsEnabled
      ? ScriptScheduleCadence.NextWindowAfter(schedule, _timeProvider.GetUtcNow())
      : null;

    appDb.ScriptSchedules.Add(schedule);

    await appDb.ExecuteInTransaction(
      async () =>
      {
        await appDb.SaveChangesAsync(cancellationToken);

        appDb.AuditLogs.Add(_auditLogFactory.Create(
          AuditLogActions.ScriptScheduleCreated,
          User.ToPrincipalDescriptor(),
          AuditLogTargetTypes.ScriptSchedule,
          schedule.Id,
          resolvedTenantId,
          after: Snapshot(schedule)));

        await appDb.SaveChangesAsync(cancellationToken);
      },
      cancellationToken);

    return CreatedAtAction(
      nameof(Get),
      new { scheduleId = schedule.Id, tenantId = resolvedTenantId },
      schedule.ToV1ScheduleDto());
  }

  [HttpDelete("{scheduleId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesDelete)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<IActionResult> Delete(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scheduleId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var schedule = await appDb.ScriptSchedules
      .Include(x => x.Targets)
      .FirstOrDefaultAsync(x => x.Id == scheduleId && x.TenantId == resolvedTenantId, cancellationToken);

    if (schedule is null)
    {
      return NotFound();
    }

    var before = Snapshot(schedule);

    // Targets and runs belong to the schedule and go with it, which is configured in AppDb. A schedule
    // row without its targets or history has no reader, so there is nothing to keep addressable.
    appDb.ScriptSchedules.Remove(schedule);
    appDb.AuditLogs.Add(_auditLogFactory.Create(
      AuditLogActions.ScriptScheduleDeleted,
      User.ToPrincipalDescriptor(),
      AuditLogTargetTypes.ScriptSchedule,
      scheduleId,
      resolvedTenantId,
      before: before));

    await appDb.SaveChangesAsync(cancellationToken);

    return NoContent();
  }

  [HttpGet("{scheduleId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesRead)]
  [ProducesResponseType<ScriptScheduleDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptScheduleDto>> Get(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scheduleId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var schedule = await appDb.ScriptSchedules
      .AsNoTracking()
      .Include(x => x.Targets)
      .FirstOrDefaultAsync(x => x.Id == scheduleId && x.TenantId == resolvedTenantId, cancellationToken);

    return schedule is null ? NotFound() : Ok(schedule.ToV1ScheduleDto());
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesRead)]
  [ProducesResponseType<ScriptSchedulesResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<ScriptSchedulesResponseDto>> GetAll(
    [FromServices] AppDb appDb,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var schedules = await appDb.ScriptSchedules
      .AsNoTracking()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == resolvedTenantId)
      .OrderBy(x => x.Name)
      .ToListAsync(cancellationToken);

    return Ok(new ScriptSchedulesResponseDto
    {
      Items = schedules.Select(schedule => schedule.ToV1ScheduleDto()).ToList(),
    });
  }

  [HttpGet("{scheduleId:guid}/runs/{runId:guid}/results/{resultId:guid}/output")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesRead)]
  [ProducesResponseType<ScriptRunResultOutputDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptRunResultOutputDto>> GetResultOutput(
    [FromServices] AppDb appDb,
    [FromServices] IDeviceAccessScopeResolver scopeResolver,
    [FromRoute] Guid scheduleId,
    [FromRoute] Guid runId,
    [FromRoute] Guid resultId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var executable = await appDb.Devices
      .AsNoTracking()
      .ApplyDeviceAccessScope(User, scopeResolver, cancellationToken, PermissionNames.DeviceScriptExecute);

    var result = await appDb.ScriptRunResults
      .AsNoTracking()
      .Where(x => x.Id == resultId && x.RunId == runId && x.TenantId == resolvedTenantId)
      .Where(x => x.Run!.ScheduleId == scheduleId)
      .Where(x => x.DeviceId != null && executable.Any(d => d.Id == x.DeviceId))
      .Select(x => new ScriptRunResultOutputDto(x.Stdout, x.StdoutTruncated, x.Stderr, x.StderrTruncated))
      .FirstOrDefaultAsync(cancellationToken);

    return result is null ? NotFound() : Ok(result);
  }

  [HttpPost("target-preview")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesRead)]
  [ProducesResponseType<ScriptTargetPreviewResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptTargetPreviewResponseDto>> PreviewTargets(
    [FromServices] AppDb appDb,
    [FromServices] IScriptScheduleTargetResolver targetResolver,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptTargetPreviewRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (await ValidateTargets(appDb, resolvedTenantId, request.Targets, cancellationToken) is { } targetsProblem)
    {
      return targetsProblem;
    }

    // The editor previews unsaved edits, so the targets come from the request rather than a stored row.
    var targets = ToTargets(resolvedTenantId, request.Targets);

    var matched = await targetResolver.ResolveDeviceIds(
      appDb, resolvedTenantId, targets, request.TargetFilterMatchMode, cancellationToken);

    var readable = await GetExecutableDevices(appDb, resolvedTenantId, matched, cancellationToken);
    var ordered = readable.OrderBy(x => x.Name).ToList();

    var page = Math.Max(0, request.Page);
    var pageSize = Math.Clamp(request.PageSize, 1, 200);

    return Ok(new ScriptTargetPreviewResponseDto(
      [.. ordered.Skip(page * pageSize).Take(pageSize).Select(x =>
        new ScriptTargetPreviewDeviceDto(x.Id, x.Name, x.Alias, x.IsOnline, x.Customer?.Name))],
      ordered.Count));
  }

  [HttpPost("{scheduleId:guid}/run")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesWrite)]
  [ProducesResponseType<ScriptScheduleDto>(StatusCodes.Status202Accepted)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptScheduleDto>> RunNow(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scheduleId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var schedule = await appDb.ScriptSchedules
      .Include(x => x.Targets)
      .FirstOrDefaultAsync(x => x.Id == scheduleId && x.TenantId == resolvedTenantId, cancellationToken);

    if (schedule is null)
    {
      return NotFound();
    }

    if (schedule.Targets.Count == 0)
    {
      return Problem(
        detail: "Add a target to this schedule before running it.",
        title: "Invalid targets",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (await RequireTargetExecuteReach(
      appDb,
      resolvedTenantId,
      schedule.Targets,
      schedule.TargetFilterMatchMode,
      cancellationToken) is { } reachProblem)
    {
      return reachProblem;
    }

    // The request only asks for a run. Whichever instance claims the schedule performs it, which is
    // what keeps two instances from both acting on the same request.
    schedule.RunOnDemand = true;
    await appDb.SaveChangesAsync(cancellationToken);

    return AcceptedAtAction(
      nameof(Get),
      new { scheduleId = schedule.Id, tenantId = resolvedTenantId },
      schedule.ToV1ScheduleDto());
  }

  [HttpPost("{scheduleId:guid}/runs/{runId:guid}/results/search")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesRead)]
  [ProducesResponseType<ScriptRunResultsResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptRunResultsResponseDto>> SearchResults(
    [FromServices] AppDb appDb,
    [FromServices] IDeviceAccessScopeResolver scopeResolver,
    [FromServices] ILogger<ScriptSchedulesController> logger,
    [FromRoute] Guid scheduleId,
    [FromRoute] Guid runId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptRunResultSearchRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var runExists = await appDb.ScriptRuns
      .AnyAsync(
        x => x.Id == runId && x.ScheduleId == scheduleId && x.TenantId == resolvedTenantId,
        cancellationToken);

    if (!runExists)
    {
      return NotFound();
    }

    // The execute scope is part of the query rather than a filter over materialized rows, so the count
    // and the page both describe only the devices the caller reaches.
    var executable = await appDb.Devices
      .AsNoTracking()
      .ApplyDeviceAccessScope(User, scopeResolver, cancellationToken, PermissionNames.DeviceScriptExecute);

    var isRelationalDatabase = appDb.Database.IsRelational();

    var query = appDb.ScriptRunResults
      .AsNoTracking()
      .Where(x => x.RunId == runId && x.TenantId == resolvedTenantId)
      .Where(x => x.DeviceId != null && executable.Any(d => d.Id == x.DeviceId))
      .FilterBySearchText(request.SearchText, isRelationalDatabase)
      .FilterByColumnFilters(request.FilterDefinitions, isRelationalDatabase, logger);

    var totalItems = await query.CountAsync(cancellationToken);
    var (page, pageSize) = ClampPage(request.Page, request.PageSize);

    var items = await query
      .ApplySorting(request.SortDefinitions)
      .Skip(page * pageSize)
      .Take(pageSize)
      .Select(x => new ScriptRunResultDto(
        x.Id,
        x.RunId,
        x.DeviceId,
        x.DeviceName ?? string.Empty,
        x.Alias ?? string.Empty,
        x.CustomerName ?? string.Empty,
        x.Status,
        x.StartedAt,
        x.FinishedAt,
        x.ExitCode,
        x.Reason))
      .ToListAsync(cancellationToken);

    return Ok(new ScriptRunResultsResponseDto
    {
      Items = items,
      TotalItems = totalItems,
    });
  }

  [HttpPost("{scheduleId:guid}/runs/search")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesRead)]
  [ProducesResponseType<ScriptRunsResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptRunsResponseDto>> SearchRuns(
    [FromServices] AppDb appDb,
    [FromServices] ILogger<ScriptSchedulesController> logger,
    [FromRoute] Guid scheduleId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptRunSearchRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var scheduleExists = await appDb.ScriptSchedules
      .AnyAsync(x => x.Id == scheduleId && x.TenantId == resolvedTenantId, cancellationToken);

    if (!scheduleExists)
    {
      return NotFound();
    }

    var query = appDb.ScriptRuns
      .AsNoTracking()
      .Where(x => x.ScheduleId == scheduleId && x.TenantId == resolvedTenantId)
      .FilterByColumnFilters(request.FilterDefinitions, logger);

    var totalItems = await query.CountAsync(cancellationToken);
    var (page, pageSize) = ClampPage(request.Page, request.PageSize);

    var runs = await query
      .ApplySorting(request.SortDefinitions)
      .Skip(page * pageSize)
      .Take(pageSize)
      .Select(x => new { x.Id, x.ScheduleId, x.StartedAt })
      .ToListAsync(cancellationToken);

    var runIds = runs.Select(x => x.Id).ToList();

    // A run's outcome is read from its device rows rather than stored alongside them, so nothing has to
    // keep a second copy in step as results land. Only the page's runs are aggregated.
    var counts = await appDb.ScriptRunResults
      .AsNoTracking()
      .Where(x => runIds.Contains(x.RunId))
      .GroupBy(x => x.RunId)
      .Select(g => new
      {
        RunId = g.Key,
        Total = g.Count(),
        Succeeded = g.Count(x => x.Status == ScriptRunResultStatus.Succeeded),
        Failed = g.Count(x =>
          x.Status == ScriptRunResultStatus.Failed ||
          x.Status == ScriptRunResultStatus.TimedOut),
        Skipped = g.Count(x =>
          x.Status == ScriptRunResultStatus.Unauthorized ||
          x.Status == ScriptRunResultStatus.Expired ||
          x.Status == ScriptRunResultStatus.Cancelled),
        Pending = g.Count(x =>
          x.Status == ScriptRunResultStatus.Created ||
          x.Status == ScriptRunResultStatus.Dispatched),
        FinishedAt = g.Max(x => x.FinishedAt),
      })
      .ToListAsync(cancellationToken);

    var byRun = counts.ToDictionary(x => x.RunId);
    var items = new List<ScriptRunDto>(runs.Count);

    foreach (var run in runs)
    {
      var c = byRun.GetValueOrDefault(run.Id);
      var total = c?.Total ?? 0;
      var succeeded = c?.Succeeded ?? 0;
      var failed = c?.Failed ?? 0;
      var skipped = c?.Skipped ?? 0;
      var pending = c?.Pending ?? 0;

      // A run that reached no device at all has no rows, and reads as failed rather than as a green run.
      var status =
        pending > 0 ? ScriptRunStatus.InProgress :
        total == 0 || succeeded == 0 ? ScriptRunStatus.Failed :
        failed > 0 || skipped > 0 ? ScriptRunStatus.PartiallyCompleted :
        ScriptRunStatus.Completed;

      items.Add(new ScriptRunDto(
        run.Id,
        run.ScheduleId,
        run.StartedAt,
        pending > 0 ? null : c?.FinishedAt,
        status,
        total,
        succeeded,
        failed,
        skipped));
    }

    return Ok(new ScriptRunsResponseDto { Items = items, TotalItems = totalItems });
  }

  [HttpPut("{scheduleId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptSchedulesWrite)]
  [ProducesResponseType<ScriptScheduleDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<ActionResult<ScriptScheduleDto>> Update(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scheduleId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptScheduleUpdateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (Validate(request.Name, request.RepeatInterval, request.StartAt, request.TimeZoneId, request.WeekDays) is { } validationProblem)
    {
      return validationProblem;
    }

    if (await ScriptExists(appDb, resolvedTenantId, request.ScriptId, cancellationToken) is { } scriptProblem)
    {
      return scriptProblem;
    }

    if (await ValidateTargets(appDb, resolvedTenantId, request.Targets, cancellationToken) is { } targetsProblem)
    {
      return targetsProblem;
    }

    var schedule = await appDb.ScriptSchedules
      .Include(x => x.Targets)
      .FirstOrDefaultAsync(x => x.Id == scheduleId && x.TenantId == resolvedTenantId, cancellationToken);

    if (schedule is null)
    {
      return NotFound();
    }

    var targetRows = ToTargets(resolvedTenantId, request.Targets);

    // A disabled schedule runs nothing and every save that enables it re-checks reach, so a grant revoked after the fact cannot strand the owner unable to stop or rename the schedule.
    if (request.IsEnabled &&
      await RequireTargetExecuteReach(
        appDb,
        resolvedTenantId,
        targetRows,
        request.TargetFilterMatchMode,
        cancellationToken) is { } reachProblem)
    {
      return reachProblem;
    }

    if (await IsNameTaken(appDb, resolvedTenantId, request.Name, scheduleId, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    var cadenceChanged =
      schedule.RepeatInterval != request.RepeatInterval ||
      schedule.StartAt != request.StartAt ||
      schedule.TimeZoneId != request.TimeZoneId ||
      schedule.WeekDays != request.WeekDays;
    var justEnabled = !schedule.IsEnabled && request.IsEnabled;
    var before = Snapshot(schedule);

    schedule.Name = request.Name;
    schedule.ScriptId = request.ScriptId;
    schedule.RepeatInterval = request.RepeatInterval;
    schedule.StartAt = request.StartAt;
    schedule.TimeZoneId = request.TimeZoneId;
    schedule.TargetFilterMatchMode = request.TargetFilterMatchMode;
    schedule.WeekDays = request.WeekDays;
    schedule.UpdatedAt = _timeProvider.GetUtcNow();

    // A moved anchor or unit invalidates the stamped window, which would wait out a cadence it no longer has.
    if (request.IsEnabled && (justEnabled || cadenceChanged || schedule.NextRunAt is null))
    {
      schedule.NextRunAt = ScriptScheduleCadence.NextWindowAfter(schedule, _timeProvider.GetUtcNow());
    }

    schedule.IsEnabled = request.IsEnabled;

    appDb.ScriptScheduleTargets.RemoveRange(schedule.Targets);

    schedule.Targets = targetRows;

    appDb.AuditLogs.Add(_auditLogFactory.Create(
      AuditLogActions.ScriptScheduleUpdated,
      User.ToPrincipalDescriptor(),
      AuditLogTargetTypes.ScriptSchedule,
      scheduleId,
      resolvedTenantId,
      before: before,
      after: Snapshot(schedule)));

    await appDb.SaveChangesAsync(cancellationToken);

    return Ok(schedule.ToV1ScheduleDto());
  }

  // A page size of zero or a page index near int.MaxValue would make Skip produce a negative OFFSET.
  private static (int Page, int PageSize) ClampPage(int page, int pageSize)
  {
    var size = Math.Clamp(pageSize, 1, 200);
    return (Math.Clamp(page, 0, int.MaxValue / size), size);
  }

  private static Task<bool> IsNameTaken(
    AppDb appDb,
    Guid tenantId,
    string name,
    Guid? excludeScheduleId,
    CancellationToken cancellationToken) =>
    appDb.ScriptSchedules.AnyAsync(
      x =>
        x.TenantId == tenantId &&
        x.Name == name &&
        (excludeScheduleId == null || x.Id != excludeScheduleId),
      cancellationToken);

  private static ScriptScheduleSnapshot Snapshot(ScriptSchedule schedule) =>
    new(
      schedule.Name,
      schedule.ScriptId,
      schedule.RepeatInterval,
      schedule.StartAt,
      schedule.TimeZoneId,
      schedule.WeekDays,
      schedule.IsEnabled,
      schedule.TargetFilterMatchMode,
      [
        .. schedule.Targets.Select(target => new ScriptScheduleTargetSnapshot(
          target.Kind,
          target.DeviceId,
          target.DeviceGroupId,
          target.TagId,
          target.CustomerId))
      ]);

  // Only the id the kind selects is stored, because a stray id from another kind reaches the foreign keys unvalidated, 
  // the 400 that validates the matching kind never checks it, and a cross-tenant id would dangle when its tenant deletes the row.
  private static List<ScriptScheduleTarget> ToTargets(
    Guid tenantId,
    IReadOnlyList<ScriptScheduleTargetDto>? targets) =>
    [
      .. (targets ?? []).Select(target => new ScriptScheduleTarget
      {
        TenantId = tenantId,
        Kind = target.Kind,
        DeviceId = target.Kind == ScriptScheduleTargetKind.Device ? target.DeviceId : null,
        DeviceGroupId = target.Kind == ScriptScheduleTargetKind.DeviceGroup ? target.DeviceGroupId : null,
        TagId = target.Kind == ScriptScheduleTargetKind.Tag ? target.TagId : null,
        CustomerId = target.Kind == ScriptScheduleTargetKind.Customer ? target.CustomerId : null,
      }),
    ];

  /// <summary>
  /// The named devices the caller may run scripts on. A run across ten devices shows just the rows for
  /// the devices the caller reaches, and a device that is gone has nothing to authorize against.
  /// </summary>
  private async Task<List<Device>> GetExecutableDevices(
    AppDb appDb,
    Guid tenantId,
    List<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    if (User.ToPrincipalDescriptor() is not { } principal || deviceIds.Count == 0)
    {
      return [];
    }

    var devices = await appDb.Devices
      .AsNoTracking()
      .Include(x => x.DeviceGroupMembers)
      .Include(x => x.Customer)
      .Where(x => x.TenantId == tenantId && deviceIds.Contains(x.Id))
      .ToListAsync(cancellationToken);

    var decisions = await _deviceAuthorizer.EvaluateScriptExecuteBatch(principal, devices, cancellationToken);

    return [.. devices.Where(x => decisions[x.Id].Allowed)];
  }

  private ObjectResult NameConflict(string name) =>
    Problem(
      detail: $"A schedule named '{name}' already exists in this tenant.",
      title: "Name in use",
      statusCode: StatusCodes.Status409Conflict);

  /// <summary>
  /// Refuses targets that reach a device the caller cannot run scripts on. A schedule runs as its
  /// creator, so without this a schedules-write holder could repoint one at their own script and have
  /// it execute with someone else's device reach.
  /// </summary>
  private async Task<ObjectResult?> RequireTargetExecuteReach(
    AppDb appDb,
    Guid tenantId,
    List<ScriptScheduleTarget> targets,
    FilterMatchMode targetFilterMatchMode,
    CancellationToken cancellationToken)
  {
    if (targets.Count == 0)
    {
      return null;
    }

    var deviceIds = await _targetResolver.ResolveDeviceIds(
      appDb,
      tenantId,
      targets,
      targetFilterMatchMode,
      cancellationToken);

    var reachable = await GetExecutableDevices(appDb, tenantId, deviceIds, cancellationToken);

    // A target matching nothing today passes. An empty group is a legitimate thing to schedule against,
    // so the gate only constrains the devices a list reaches now; devices that join later are dispatch's
    // to judge against the creator.
    var unreachable = deviceIds.Except(reachable.Select(x => x.Id)).ToArray();

    return unreachable.Length == 0
      ? null
      : Problem(
        detail: "A schedule can only target devices you can run scripts on.",
        title: "Outside your device access",
        statusCode: StatusCodes.Status403Forbidden);
  }

  private async Task<ObjectResult?> ScriptExists(
    AppDb appDb,
    Guid tenantId,
    Guid scriptId,
    CancellationToken cancellationToken)
  {
    // An explicit tenant predicate rather than the query filter alone: the script belongs to the
    // caller's tenant or the request is forged, and the filter would not say which.
    var script = await appDb.ScriptDefinitions
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == tenantId, cancellationToken);

    if (script is null)
    {
      return Problem(
        detail: $"Script {scriptId} was not found for this tenant.",
        title: "Unknown script",
        statusCode: StatusCodes.Status404NotFound);
    }

    // A personal script may only be bound by a caller who can read it, so a schedules-write holder
    // cannot run another user's private script and read its captured output. An unreadable personal
    // script is reported as missing so its existence is not leaked. Tenant-library scripts are
    // shared, so binding one does not require the script read permission.
    if (script.OwnerUserId is not null && !await _libraryAccess.CanRead(User, tenantId, script.OwnerUserId, cancellationToken))
    {
      return Problem(
        detail: $"Script {scriptId} was not found for this tenant.",
        title: "Unknown script",
        statusCode: StatusCodes.Status404NotFound);
    }

    return null;
  }

  private ObjectResult UnknownTarget(string kind) =>
    Problem(
      detail: $"A target {kind} was not found for this tenant.",
      title: "Unknown target",
      statusCode: StatusCodes.Status404NotFound);

  private ObjectResult? Validate(
    string name,
    ScriptRepeatInterval repeatInterval,
    DateTime startAt,
    string timeZoneId,
    ScriptWeekDays? weekDays)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      return Problem(
        detail: "A schedule needs a name.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (name.Length > DtoLimits.ScriptScheduleNameMaxLength)
    {
      return Problem(
        detail: $"A schedule name may be at most {DtoLimits.ScriptScheduleNameMaxLength} characters.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (!Enum.IsDefined(repeatInterval))
    {
      return Problem(
        detail: "The interval must be hourly, daily, weekly, or monthly.",
        title: "Invalid interval",
        statusCode: StatusCodes.Status400BadRequest);
    }

    // An offset would be dropped silently, leaving the schedule at an hour the caller never asked for.
    if (startAt.Kind is not DateTimeKind.Unspecified)
    {
      return Problem(
        detail: "StartAt is a wall clock in TimeZoneId, so it must carry no offset or Z suffix.",
        title: "Invalid start time",
        statusCode: StatusCodes.Status400BadRequest);
    }

    // An id the host cannot read would stop the schedule on a later tick, long after this returned 201.
    if (!ScriptScheduleCadence.IsKnownTimeZone(timeZoneId))
    {
      return Problem(
        detail: $"'{timeZoneId}' is not a time zone this server knows.",
        title: "Invalid time zone",
        statusCode: StatusCodes.Status400BadRequest);
    }

    // A bit past Saturday would never match a day, so the schedule would silently never fire.
    if (weekDays is { } days && (days & ~ScriptWeekDays.All) != 0)
    {
      return Problem(
        detail: "WeekDays may only name days of the week.",
        title: "Invalid weekdays",
        statusCode: StatusCodes.Status400BadRequest);
    }

    return null;
  }

  /// <summary>
  /// Checks the target list. A target whose matching id is missing expands to nothing when the schedule
  /// fires, so a schedule would run against no device forever without ever saying so. The ids also have
  /// to exist in the caller's tenant: a foreign id satisfies the foreign key but expands to nothing,
  /// and an id that does not exist at all fails the insert as a 500 instead of a validation error.
  /// </summary>
  private async Task<ObjectResult?> ValidateTargets(
    AppDb appDb,
    Guid tenantId,
    IReadOnlyList<ScriptScheduleTargetDto>? targets,
    CancellationToken cancellationToken,
    bool allowEmpty = false)
  {
    if (targets is null || targets.Count == 0)
    {
      return allowEmpty ? null : Problem(
        detail: "A schedule needs at least one device, device group, tag, or customer to run against.",
        title: "Invalid targets",
        statusCode: StatusCodes.Status400BadRequest);
    }

    var incomplete = targets.Any(target => target.Kind switch
    {
      ScriptScheduleTargetKind.Device => target.DeviceId is null,
      ScriptScheduleTargetKind.DeviceGroup => target.DeviceGroupId is null,
      ScriptScheduleTargetKind.Tag => target.TagId is null,
      ScriptScheduleTargetKind.Customer => target.CustomerId is null,
      _ => true,
    });

    if (incomplete)
    {
      return Problem(
        detail: "Each target must name the device, device group, tag, or customer that its kind asks for.",
        title: "Invalid targets",
        statusCode: StatusCodes.Status400BadRequest);
    }

    var deviceIds = targets
      .Where(x => x.Kind == ScriptScheduleTargetKind.Device)
      .Select(x => x.DeviceId!.Value)
      .Distinct()
      .ToList();

    var groupIds = targets
      .Where(x => x.Kind == ScriptScheduleTargetKind.DeviceGroup)
      .Select(x => x.DeviceGroupId!.Value)
      .Distinct()
      .ToList();

    var tagIds = targets
      .Where(x => x.Kind == ScriptScheduleTargetKind.Tag)
      .Select(x => x.TagId!.Value)
      .Distinct()
      .ToList();

    var customerIds = targets
      .Where(x => x.Kind == ScriptScheduleTargetKind.Customer)
      .Select(x => x.CustomerId!.Value)
      .Distinct()
      .ToList();

    return await CheckTargets(appDb.Devices, deviceIds, "device")
      ?? await CheckTargets(appDb.DeviceGroups, groupIds, "device group")
      ?? await CheckTargets(appDb.Tags, tagIds, "tag")
      ?? await CheckTargets(appDb.Customers, customerIds, "customer");

    async Task<ObjectResult?> CheckTargets<TEntity>(DbSet<TEntity> set, List<Guid> ids, string kind)
      where TEntity : TenantEntityBase
    {
      if (ids.Count == 0)
      {
        return null;
      }

      var known = await set
        .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
        .CountAsync(cancellationToken);

      return known == ids.Count ? null : UnknownTarget(kind);
    }
  }
}
