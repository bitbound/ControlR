using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Extensions.Dtos.V1;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.Scripts;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

using ControlR.Web.Server.Services.Authorization.Capabilities;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Constants;
namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// The tenant's script library and each user's personal library. A null owner marks the shared
/// tenant library; a non-null owner marks that user's personal library. Every operation is
/// tenant-scoped by the required tenantId query parameter, and the list omits script bodies so a
/// tenant with hundreds of scripts still loads the tree in one small call.
/// </summary>
[Route(HttpConstants.V1.ScriptsEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class ScriptsController(
  TimeProvider timeProvider,
  IScriptLibraryAccess libraryAccess,
  IAuditLogFactory auditLogFactory) : ControllerBase
{
  internal const string ScriptDeletedReason = "The script was deleted before this device ran it.";

  private readonly IAuditLogFactory _auditLogFactory = auditLogFactory;
  private readonly IScriptLibraryAccess _libraryAccess = libraryAccess;
  private readonly TimeProvider _timeProvider = timeProvider;

  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyWrite)]
  [ProducesResponseType<ScriptResponseDto>(StatusCodes.Status201Created)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<ActionResult<ScriptResponseDto>> Create(
    [FromServices] AppDb appDb,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptCreateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (Validate(request.Name, request.Description, request.Content, request.TimeoutSeconds) is { } validationProblem)
    {
      return validationProblem;
    }

    var (folder, folderProblem) = await LoadFolder(appDb, resolvedTenantId, request.FolderId, cancellationToken);
    if (folderProblem is not null)
    {
      return folderProblem;
    }

    // A personal request must land in the caller's own library. Filing it into a folder owned by
    // the tenant or by another user is refused rather than silently publishing it. Otherwise the
    // folder's owner decides the library.
    Guid? ownerId;
    if (request.Personal)
    {
      if (!User.TryGetUserId(out var personalOwnerId))
      {
        return Forbid();
      }

      if (folder is not null && folder.OwnerUserId != personalOwnerId)
      {
        return PersonalLibraryMismatchProblem();
      }

      ownerId = personalOwnerId;
    }
    else
    {
      ownerId = folder?.OwnerUserId;
    }

    if (!await _libraryAccess.CanMutate(User, resolvedTenantId, ownerId, PermissionNames.TenantScriptsWrite, cancellationToken))
    {
      return Forbid();
    }

    if (await IsNameTaken(appDb, resolvedTenantId, request.FolderId, ownerId, request.Name, null, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    var script = new ScriptDefinition
    {
      TenantId = resolvedTenantId,
      Name = request.Name,
      Description = request.Description,
      Content = request.Content,
      FolderId = request.FolderId,
      OwnerUserId = ownerId,
      TimeoutSeconds = request.TimeoutSeconds,
    };

    await appDb.ScriptDefinitions.AddAsync(script, cancellationToken);

    // The name pre-check and the save are not atomic; the unique index turns a lost race into a
    // DbUpdateException. The save and the history row share one transaction, so a rejected insert
    // leaves no history row behind, and the confirmation query runs after the rollback rather than
    // inside the aborted transaction.
    try
    {
      await appDb.ExecuteInTransaction(
        async () =>
        {
          await appDb.SaveChangesAsync(cancellationToken);

          appDb.AuditLogs.Add(_auditLogFactory.Create(
            AuditLogActions.ScriptCreated,
            User.ToPrincipalDescriptor(),
            AuditLogTargetTypes.ScriptDefinition,
            script.Id,
            resolvedTenantId,
            after: Snapshot(script)));

          await appDb.SaveChangesAsync(cancellationToken);
        },
        cancellationToken);
    }
    catch (DbUpdateException)
    {
      if (!await IsNameTaken(appDb, resolvedTenantId, request.FolderId, ownerId, request.Name, null, cancellationToken))
      {
        throw;
      }

      return NameConflict(request.Name);
    }

    return CreatedAtAction(
      nameof(Get),
      new { scriptId = script.Id, tenantId = resolvedTenantId },
      script.ToV1ResponseDto());
  }

  [HttpDelete("{scriptId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyDelete)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<IActionResult> Delete(
    [FromServices] AppDb appDb,
    [FromServices] IAuthorizationService authorizationService,
    [FromRoute] Guid scriptId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var script = await appDb.ScriptDefinitions
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null)
    {
      return NotFound();
    }

    if (!await _libraryAccess.CanMutate(User, resolvedTenantId, script.OwnerUserId, PermissionNames.TenantScriptsDelete, cancellationToken))
    {
      return Forbid();
    }

    var hasDependentSchedules = await appDb.ScriptSchedules.AnyAsync(x => x.ScriptId == scriptId, cancellationToken);

    // Deleting a script stops the schedules that still run it, so a caller with some also needs the schedule write permission.
    var scheduleWritePermissionVerified =
      (await authorizationService.AuthorizeAsync(User, PolicyNames.RequireScriptSchedulesWrite)).Succeeded;

    if (hasDependentSchedules && !scheduleWritePermissionVerified)
    {
      return Forbid();
    }

    var now = _timeProvider.GetUtcNow();
    var deleted = 0;
    var before = Snapshot(script);

    await appDb.ExecuteInTransaction(
      async () =>
      {
        // The delete clears the link that finds these runs, so they are read first, and only runs
        // still holding waiting rows matter.
        var runIds = await appDb.ScriptRuns
          .IgnoreQueryFilters()
          .Where(x => x.ScriptId == scriptId &&
            appDb.ScriptRunResults.IgnoreQueryFilters().Any(r => r.RunId == x.Id &&
              (r.Status == ScriptRunResultStatus.Created || r.Status == ScriptRunResultStatus.Dispatched)))
          .Select(x => x.Id)
          .ToListAsync(cancellationToken);

        // The delete nulls the schedules' link, so the ids to stop are read before it.
        var dependentScheduleIds = await appDb.ScriptSchedules
          .Where(x => x.TenantId == resolvedTenantId && x.ScriptId == scriptId)
          .Select(x => x.Id)
          .ToListAsync(cancellationToken);

        // Only a caller cleared to edit schedules may delete beside a schedule that attached after the check.
        deleted = await appDb.ScriptDefinitions
          .Where(x => x.Id == scriptId && x.TenantId == resolvedTenantId &&
            (scheduleWritePermissionVerified || !appDb.ScriptSchedules.Any(s => s.ScriptId == x.Id)))
          .ExecuteDeleteCompat(appDb, cancellationToken);

        if (deleted == 0)
        {
          return;
        }

        // A stopped schedule keeps its run history and stays off until an editor chooses a new script.
        if (dependentScheduleIds.Count > 0)
        {
          await appDb.ScriptSchedules
            .Where(x => dependentScheduleIds.Contains(x.Id))
            .ExecuteUpdateCompat(
              appDb,
              query => query.ExecuteUpdateAsync(
                setters => setters
                  .SetProperty(x => x.IsEnabled, false)
                  .SetProperty(x => x.NextRunAt, (DateTimeOffset?)null)
                  .SetProperty(x => x.RunOnDemand, false)
                  .SetProperty(x => x.UpdatedAt, now),
                cancellationToken),
              entity =>
              {
                entity.IsEnabled = false;
                entity.NextRunAt = null;
                entity.RunOnDemand = false;
                entity.UpdatedAt = now;
              },
              cancellationToken);

          foreach (var scheduleId in dependentScheduleIds)
          {
            appDb.AuditLogs.Add(_auditLogFactory.Create(
              AuditLogActions.ScriptScheduleAutoDisabled,
              User.ToPrincipalDescriptor(),
              AuditLogTargetTypes.ScriptSchedule,
              scheduleId,
              resolvedTenantId));
          }
        }

        // A run outlives its schedule's move to another script, so its waiting rows stop with the script.
        await appDb.ScriptRunResults
          .IgnoreQueryFilters()
          .Where(x => runIds.Contains(x.RunId) &&
            (x.Status == ScriptRunResultStatus.Created || x.Status == ScriptRunResultStatus.Dispatched))
          .ExecuteUpdateCompat(
            appDb,
            query => query.ExecuteUpdateAsync(
              setters => setters
                .SetProperty(x => x.Status, ScriptRunResultStatus.Cancelled)
                .SetProperty(x => x.Reason, ScriptDeletedReason)
                .SetProperty(x => x.FinishedAt, now),
              cancellationToken),
            entity =>
            {
              entity.Status = ScriptRunResultStatus.Cancelled;
              entity.Reason = ScriptDeletedReason;
              entity.FinishedAt = now;
            },
            cancellationToken);

        appDb.AuditLogs.Add(_auditLogFactory.Create(
          AuditLogActions.ScriptDeleted,
          User.ToPrincipalDescriptor(),
          AuditLogTargetTypes.ScriptDefinition,
          scriptId,
          resolvedTenantId,
          before: before));

        await appDb.SaveChangesAsync(cancellationToken);
      },
      cancellationToken);

    if (deleted == 0)
    {
      // The script vanished underneath the call, or a schedule now uses it and the caller lacks the permission.
      return await appDb.ScriptDefinitions.AnyAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken)
        ? Forbid()
        : NotFound();
    }

    return NoContent();
  }

  [HttpGet("{scriptId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyRead)]
  [ProducesResponseType<ScriptResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<ScriptResponseDto>> Get(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scriptId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var script = await appDb.ScriptDefinitions
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null || !await _libraryAccess.CanRead(User, resolvedTenantId, script.OwnerUserId, cancellationToken))
    {
      return NotFound();
    }

    return Ok(script.ToV1ResponseDto());
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyRead)]
  [ProducesResponseType<ScriptsResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<ScriptsResponseDto>> GetAll(
    [FromServices] AppDb appDb,
    [FromQuery] Guid tenantId,
    [FromQuery] Guid? folderId = null,
    [FromQuery] string? search = null,
    CancellationToken cancellationToken = default)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var access = await _libraryAccess.GetReadAccess(User, resolvedTenantId, cancellationToken);
    var callerId = User.TryGetUserId(out var userId) ? userId : Guid.Empty;

    var query = appDb.ScriptDefinitions
      .AsNoTracking()
      .Where(x => x.TenantId == resolvedTenantId)
      .Where(x =>
        (x.OwnerUserId == null && access.Tenant) ||
        (x.OwnerUserId == callerId && access.Own) ||
        (x.OwnerUserId != null && x.OwnerUserId != callerId && access.Others));

    if (folderId is { } folder)
    {
      query = query.Where(x => x.FolderId == folder);
    }

    if (!string.IsNullOrWhiteSpace(search))
    {
      var term = search.Trim();

      if (appDb.Database.IsRelational())
      {
        // Escape LIKE wildcards so a term such as "100%" matches literally, and pass the escape
        // character to ILIKE or PostgreSQL treats the backslashes as inert.
        var escaped = term.EscapeLikePattern();
        query = query.Where(x =>
          EF.Functions.ILike(x.Name, $"%{escaped}%", PostgresQueryHelper.LikeEscapeCharacter) ||
          (x.Description != null && EF.Functions.ILike(x.Description, $"%{escaped}%", PostgresQueryHelper.LikeEscapeCharacter)));
      }
      else
      {
        // The in-memory provider has no ILIKE translation. Compare literal text instead.
        query = query.Where(x =>
          x.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
          (x.Description != null && x.Description.Contains(term, StringComparison.CurrentCultureIgnoreCase)));
      }
    }

    var items = await query
      .OrderBy(x => x.Name)
      // Named in the projection rather than through ToV1SummaryDto, because a method call in the
      // top-level Select is client-evaluated: it binds every column, including the script body, which is
      // the one thing a list must not fetch.
      .Select(x => new V1Dtos.Scripts.ScriptSummaryDto(
        x.Id,
        x.Name,
        x.Description,
        x.FolderId,
        x.CreatedAt,
        x.UpdatedAt,
        x.OwnerUserId))
      .ToListAsync(cancellationToken);

    return Ok(new ScriptsResponseDto { Items = items });
  }

  /// <summary>
  /// The schedules that still run this script. A script delete stops them, so a caller reads this
  /// first to warn the user.
  /// </summary>
  [HttpGet("{scriptId:guid}/schedules")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyRead)]
  [ProducesResponseType<DependentSchedulesResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<DependentSchedulesResponseDto>> GetDependentSchedules(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scriptId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var script = await appDb.ScriptDefinitions
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null || !await _libraryAccess.CanRead(User, resolvedTenantId, script.OwnerUserId, cancellationToken))
    {
      return NotFound();
    }

    var items = await appDb.ScriptSchedules
      .AsNoTracking()
      .Where(x => x.ScriptId == scriptId && x.TenantId == resolvedTenantId)
      .OrderBy(x => x.Name)
      .Select(x => new DependentScheduleDto(x.Id, x.Name))
      .ToListAsync(cancellationToken);

    return Ok(new DependentSchedulesResponseDto { Items = items });
  }

  /// <summary>
  /// Moves a script between folders without rewriting its body. The list endpoints omit script
  /// content, so a move through the full update would first fetch the body and then write it back,
  /// overwriting any edit saved in between. The response carries only the version the move stamped:
  /// this endpoint is gated on scripts write alone, and returning the full script DTO would hand the
  /// body to a caller who was never granted scripts read.
  /// </summary>
  [HttpPut("{scriptId:guid}/folder")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyWrite)]
  [ProducesResponseType<ScriptMoveResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<IActionResult> Move(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scriptId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptMoveRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var script = await appDb.ScriptDefinitions
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null)
    {
      return NotFound();
    }

    if (!await _libraryAccess.CanMutate(User, resolvedTenantId, script.OwnerUserId, PermissionNames.TenantScriptsWrite, cancellationToken))
    {
      return Forbid();
    }

    var (folder, folderProblem) = await LoadFolder(appDb, resolvedTenantId, request.FolderId, cancellationToken);
    if (folderProblem is not null)
    {
      return folderProblem;
    }

    // A script stays in its library; a move may not carry it into a folder owned by someone else
    // or into the tenant tree.
    if (folder is not null && folder.OwnerUserId != script.OwnerUserId)
    {
      return OwnerMismatchProblem();
    }

    if (await IsNameTaken(appDb, resolvedTenantId, request.FolderId, script.OwnerUserId, script.Name, scriptId, cancellationToken))
    {
      return NameConflict(script.Name);
    }

    var beforeMove = Snapshot(script);
    script.FolderId = request.FolderId;
    var updatedAt = _timeProvider.GetUtcNow();
    script.UpdatedAt = updatedAt;

    // The history row joins the move's own save, so a name that loses the race leaves no row behind.
    appDb.AuditLogs.Add(_auditLogFactory.Create(
      AuditLogActions.ScriptMoved,
      User.ToPrincipalDescriptor(),
      AuditLogTargetTypes.ScriptDefinition,
      scriptId,
      resolvedTenantId,
      before: beforeMove,
      after: Snapshot(script)));

    var saveResult = await appDb.SaveChangesOrConfirmConflict<ScriptDefinition>(
      x => x.TenantId == resolvedTenantId && x.FolderId == request.FolderId && x.OwnerUserId == script.OwnerUserId && x.Name == script.Name && x.Id != scriptId,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return NameConflict(script.Name);
    }

    // The move stamps the version the next save must echo, and a bodyless answer would leave the mover
    // echoing a version the move already superseded, so the stamped version travels and nothing else does.
    return Ok(new ScriptMoveResponseDto(updatedAt));
  }

  [HttpPut("{scriptId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyWrite)]
  [ProducesResponseType<ScriptResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
  public async Task<ActionResult<ScriptResponseDto>> Update(
    [FromServices] AppDb appDb,
    [FromServices] IScriptReachGate scriptReach,
    [FromServices] IScriptScheduleTargetResolver targetResolver,
    [FromRoute] Guid scriptId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptUpdateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (Validate(request.Name, request.Description, request.Content, request.TimeoutSeconds) is { } validationProblem)
    {
      return validationProblem;
    }

    var script = await appDb.ScriptDefinitions
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null)
    {
      return NotFound();
    }

    if (!await _libraryAccess.CanMutate(User, resolvedTenantId, script.OwnerUserId, PermissionNames.TenantScriptsWrite, cancellationToken))
    {
      return Forbid();
    }

    if ((request.Content != script.Content || request.TimeoutSeconds != script.TimeoutSeconds) &&
      await RequireDependentScheduleReach(
        appDb, scriptReach, targetResolver, resolvedTenantId, scriptId, cancellationToken) is { } reachProblem)
    {
      return reachProblem;
    }

    var (folder, folderProblem) = await LoadFolder(appDb, resolvedTenantId, request.FolderId, cancellationToken);
    if (folderProblem is not null)
    {
      return folderProblem;
    }

    if (folder is not null && folder.OwnerUserId != script.OwnerUserId)
    {
      return OwnerMismatchProblem();
    }

    if (await IsNameTaken(appDb, resolvedTenantId, request.FolderId, script.OwnerUserId, request.Name, scriptId, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    var updatedAt = _timeProvider.GetUtcNow();
    var before = Snapshot(script);
    var rows = 0;

    // The echoed version makes the write conditional, so a save on a stale read conflicts instead of silently overwriting the other editor.
    // The bulk update bypasses the change tracker, so its history row cannot ride the same save; one transaction covers both.
    try
    {
      await appDb.ExecuteInTransaction(
        async () =>
        {
          rows = await appDb.ScriptDefinitions
            .Where(x => x.Id == scriptId && x.TenantId == resolvedTenantId && x.UpdatedAt == request.UpdatedAt)
            .ExecuteUpdateCompat(
              appDb,
              query => query.ExecuteUpdateAsync(
                setters => setters
                  .SetProperty(x => x.Name, request.Name)
                  .SetProperty(x => x.Description, request.Description)
                  .SetProperty(x => x.Content, request.Content)
                  .SetProperty(x => x.FolderId, request.FolderId)
                  .SetProperty(x => x.TimeoutSeconds, request.TimeoutSeconds)
                  .SetProperty(x => x.UpdatedAt, updatedAt),
                cancellationToken),
              entity =>
              {
                entity.Name = request.Name;
                entity.Description = request.Description;
                entity.Content = request.Content;
                entity.FolderId = request.FolderId;
                entity.TimeoutSeconds = request.TimeoutSeconds;
                entity.UpdatedAt = updatedAt;
              },
              cancellationToken);

          if (rows == 0)
          {
            return;
          }

          appDb.AuditLogs.Add(_auditLogFactory.Create(
            AuditLogActions.ScriptUpdated,
            User.ToPrincipalDescriptor(),
            AuditLogTargetTypes.ScriptDefinition,
            scriptId,
            resolvedTenantId,
            before: before,
            after: new ScriptSnapshot(
              request.Name,
              request.Description,
              request.Content,
              request.FolderId,
              script.OwnerUserId,
              request.TimeoutSeconds)));

          await appDb.SaveChangesAsync(cancellationToken);
        },
        cancellationToken);
    }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
    {
      // The bulk update throws the provider exception unwrapped, so a concurrent rename that hits the unique index arrives raw; confirm the name and map it to the same 409 the tracked save produced.
      // The transaction has already rolled back, so this query runs outside it.
      if (await IsNameTaken(appDb, resolvedTenantId, request.FolderId, script.OwnerUserId, request.Name, scriptId, cancellationToken))
      {
        return NameConflict(request.Name);
      }

      throw;
    }

    if (rows == 0)
    {
      return Problem(
        detail: "This script changed since you loaded it. Reload it before saving your edits.",
        title: "Conflict",
        statusCode: StatusCodes.Status412PreconditionFailed);
    }

    var updated = await appDb.ScriptDefinitions
      .AsNoTracking()
      .FirstAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    return Ok(updated.ToV1ResponseDto());
  }

  private static Task<bool> IsNameTaken(
    AppDb appDb,
    Guid tenantId,
    Guid? folderId,
    Guid? ownerId,
    string name,
    Guid? excludeScriptId,
    CancellationToken cancellationToken) =>
    appDb.ScriptDefinitions.AnyAsync(
      x =>
        x.TenantId == tenantId &&
        x.FolderId == folderId &&
        x.OwnerUserId == ownerId &&
        x.Name == name &&
        (excludeScriptId == null || x.Id != excludeScriptId),
      cancellationToken);

  private static ScriptSnapshot Snapshot(ScriptDefinition script) =>
    new(
      script.Name,
      script.Description,
      script.Content,
      script.FolderId,
      script.OwnerUserId,
      script.TimeoutSeconds);

  private async Task<(ScriptFolder? Folder, ObjectResult? Problem)> LoadFolder(
    AppDb appDb,
    Guid tenantId,
    Guid? folderId,
    CancellationToken cancellationToken)
  {
    if (folderId is not { } folder)
    {
      return (null, null);
    }

    // Deliberately an explicit tenant predicate: the folder belongs to the caller's tenant or the
    // request is forged, and a query filter alone would not say which.
    var entity = await appDb.ScriptFolders
      .FirstOrDefaultAsync(x => x.Id == folder && x.TenantId == tenantId, cancellationToken);

    return entity is null
      ? (null, Problem(
          detail: $"Folder {folder} was not found for this tenant.",
          title: "Unknown folder",
          statusCode: StatusCodes.Status404NotFound))
      : (entity, null);
  }

  private ObjectResult NameConflict(string name) =>
    Problem(
      detail: $"A script named '{name}' already exists in this folder.",
      title: "Name in use",
      statusCode: StatusCodes.Status409Conflict);

  private ObjectResult OwnerMismatchProblem() =>
    Problem(
      detail: "A script cannot move into a folder owned by a different library.",
      title: "Invalid move",
      statusCode: StatusCodes.Status409Conflict);

  private ObjectResult PersonalLibraryMismatchProblem() =>
    Problem(
      detail: "A personal script must be created at your personal root or in one of your own folders.",
      title: "Invalid library",
      statusCode: StatusCodes.Status400BadRequest);

  /// <summary>
  /// Refuses a body or timeout rewrite when a schedule bound to the script targets a device the
  /// caller cannot run scripts on. The schedule would run the new body under its creator's reach.
  /// </summary>
  private async Task<ActionResult?> RequireDependentScheduleReach(
    AppDb appDb,
    IScriptReachGate scriptReach,
    IScriptScheduleTargetResolver targetResolver,
    Guid tenantId,
    Guid scriptId,
    CancellationToken cancellationToken)
  {
    if (User.ToPrincipalDescriptor() is not { } actor)
    {
      return Problem(
        detail: "User ID not found.",
        statusCode: StatusCodes.Status400BadRequest,
        title: V1ProblemTitles.InvalidRequest);
    }

    var schedules = await appDb.ScriptSchedules
      .AsNoTracking()
      .Include(x => x.Targets)
      .Where(x => x.ScriptId == scriptId && x.TenantId == tenantId)
      .ToListAsync(cancellationToken);

    var deviceIds = new HashSet<Guid>();
    foreach (var schedule in schedules)
    {
      deviceIds.UnionWith(await targetResolver.ResolveDeviceIds(
        appDb, tenantId, schedule.Targets, schedule.TargetFilterMatchMode, cancellationToken));
    }

    var reachResult = await scriptReach.RequireReach(actor, tenantId, [.. deviceIds], cancellationToken);
    return reachResult.IsSuccess ? null : reachResult.ToActionResult();
  }

  private ObjectResult? Validate(string name, string? description, string content, int timeoutSeconds)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      return Problem(
        detail: "A script needs a name.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (name.Length > DtoLimits.ScriptNameMaxLength)
    {
      return Problem(
        detail: $"A script name may be at most {DtoLimits.ScriptNameMaxLength} characters.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (description?.Length > DtoLimits.ScriptDescriptionMaxLength)
    {
      return Problem(
        detail: $"A script description may be at most {DtoLimits.ScriptDescriptionMaxLength} characters.",
        title: "Invalid description",
        statusCode: StatusCodes.Status400BadRequest);
    }

    // A non-nullable annotation is not a runtime guarantee: an explicit JSON null binds here.
    if (content is null)
    {
      return Problem(
        detail: "A script needs a body.",
        title: "Invalid content",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (content.Length > DtoLimits.ScriptContentMaxLength)
    {
      return Problem(
        detail: $"A script body may be at most {DtoLimits.ScriptContentMaxLength} characters.",
        title: "Script too large",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (timeoutSeconds < DtoLimits.ScriptTimeoutSecondsMin)
    {
      return Problem(
        detail: $"The script timeout must be between {DtoLimits.ScriptTimeoutSecondsMin} and {DtoLimits.ScriptTimeoutSecondsMax} seconds.",
        title: "Timeout too small",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (timeoutSeconds > DtoLimits.ScriptTimeoutSecondsMax)
    {
      return Problem(
        detail: $"The script timeout must be between {DtoLimits.ScriptTimeoutSecondsMin} and {DtoLimits.ScriptTimeoutSecondsMax} seconds.",
        title: "Timeout too large",
        statusCode: StatusCodes.Status400BadRequest);
    }

    return null;
  }

}
