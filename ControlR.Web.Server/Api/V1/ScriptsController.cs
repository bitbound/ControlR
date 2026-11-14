using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Extensions.Dtos.V1;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// The tenant's script library. Every operation is tenant-scoped by the required tenantId
/// query parameter, and the list omits script bodies so a tenant with hundreds of scripts still loads
/// the tree in one small call.
/// </summary>
[Route(HttpConstants.V1.ScriptsEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class ScriptsController : ControllerBase
{
  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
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

    if (Validate(request.Name, request.Description, request.Content) is { } validationProblem)
    {
      return validationProblem;
    }

    if (await FolderExistsAsync(appDb, resolvedTenantId, request.FolderId, cancellationToken) is { } folderProblem)
    {
      return folderProblem;
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.FolderId, request.Name, null, cancellationToken))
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
    };

    await appDb.ScriptDefinitions.AddAsync(script, cancellationToken);

    // The name pre-check and the save are not atomic; the unique index turns a lost race into a
    // DbUpdateException. Confirm it as a conflict rather than leaking a 500.
    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptDefinition>(
      x => x.TenantId == resolvedTenantId && x.FolderId == request.FolderId && x.Name == request.Name,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return NameConflict(request.Name);
    }

    return CreatedAtAction(
      nameof(Get),
      new { scriptId = script.Id, tenantId = resolvedTenantId },
      script.ToV1ResponseDto());
  }

  [HttpDelete("{scriptId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<IActionResult> Delete(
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
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null)
    {
      return NotFound();
    }

    // The Restrict foreign key from schedules refuses the delete once one points at the script.
    // Say so as a conflict instead of letting the database turn it into a 500.
    if (await appDb.ScriptSchedules.AnyAsync(x => x.ScriptId == scriptId, cancellationToken))
    {
      return Problem(
        detail: $"Delete or repoint the schedule(s) using '{script.Name}' first.",
        title: "Script in use",
        statusCode: StatusCodes.Status409Conflict);
    }

    appDb.ScriptDefinitions.Remove(script);

    // The pre-check and the delete are not atomic; a schedule created in between makes the Restrict
    // foreign key refuse the delete. Confirm that as a conflict, not a 500.
    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptSchedule>(
      x => x.ScriptId == scriptId,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return Problem(
        detail: $"A schedule now uses '{script.Name}'. Delete or repoint it first.",
        title: "Script in use",
        statusCode: StatusCodes.Status409Conflict);
    }

    return NoContent();
  }

  [HttpGet("{scriptId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsRead)]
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

    if (script is null)
    {
      return NotFound();
    }

    return Ok(script.ToV1ResponseDto());
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireScriptsRead)]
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

    var query = appDb.ScriptDefinitions
      .AsNoTracking()
      .Where(x => x.TenantId == resolvedTenantId);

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
      .Select(x => x.ToV1SummaryDto())
      .ToListAsync(cancellationToken);

    return Ok(new ScriptsResponseDto { Items = items });
  }

  /// <summary>
  /// Moves a script between folders without rewriting its body. The list endpoints omit script
  /// content, so a move through the full update would first fetch the body and then write it back,
  /// overwriting any edit saved in between. The response is empty on purpose: this endpoint is
  /// gated on scripts write alone, and returning the full script DTO would hand the body to a
  /// caller who was never granted scripts read.
  /// </summary>
  [HttpPut("{scriptId:guid}/folder")]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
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

    if (await FolderExistsAsync(appDb, resolvedTenantId, request.FolderId, cancellationToken) is { } folderProblem)
    {
      return folderProblem;
    }

    var script = await appDb.ScriptDefinitions
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null)
    {
      return NotFound();
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.FolderId, script.Name, scriptId, cancellationToken))
    {
      return NameConflict(script.Name);
    }

    script.FolderId = request.FolderId;
    script.UpdatedAt = DateTimeOffset.UtcNow;

    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptDefinition>(
      x => x.TenantId == resolvedTenantId && x.FolderId == request.FolderId && x.Name == script.Name && x.Id != scriptId,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return NameConflict(script.Name);
    }

    return NoContent();
  }

  [HttpPut("{scriptId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
  [ProducesResponseType<ScriptResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<ActionResult<ScriptResponseDto>> Update(
    [FromServices] AppDb appDb,
    [FromRoute] Guid scriptId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptUpdateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (Validate(request.Name, request.Description, request.Content) is { } validationProblem)
    {
      return validationProblem;
    }

    if (await FolderExistsAsync(appDb, resolvedTenantId, request.FolderId, cancellationToken) is { } folderProblem)
    {
      return folderProblem;
    }

    var script = await appDb.ScriptDefinitions
      .FirstOrDefaultAsync(x => x.Id == scriptId && x.TenantId == resolvedTenantId, cancellationToken);

    if (script is null)
    {
      return NotFound();
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.FolderId, request.Name, scriptId, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    script.Name = request.Name;
    script.Description = request.Description;
    script.Content = request.Content;
    script.FolderId = request.FolderId;
    script.UpdatedAt = DateTimeOffset.UtcNow;

    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptDefinition>(
      x => x.TenantId == resolvedTenantId && x.FolderId == request.FolderId && x.Name == request.Name && x.Id != scriptId,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return NameConflict(request.Name);
    }

    return Ok(script.ToV1ResponseDto());
  }

  private ObjectResult NameConflict(string name) =>
    Problem(
      detail: $"A script named '{name}' already exists in this folder.",
      title: "Name in use",
      statusCode: StatusCodes.Status409Conflict);

  private async Task<ObjectResult?> FolderExistsAsync(
    AppDb appDb,
    Guid tenantId,
    Guid? folderId,
    CancellationToken cancellationToken)
  {
    if (folderId is not { } folder)
    {
      return null;
    }

    // Deliberately an explicit tenant predicate: the folder belongs to the caller's tenant or the
    // request is forged, and a query filter alone would not say which.
    var exists = await appDb.ScriptFolders
      .AnyAsync(x => x.Id == folder && x.TenantId == tenantId, cancellationToken);

    return exists
      ? null
      : Problem(
        detail: $"Folder {folder} was not found for this tenant.",
        title: "Unknown folder",
        statusCode: StatusCodes.Status404NotFound);
  }

  private static Task<bool> IsNameTakenAsync(
    AppDb appDb,
    Guid tenantId,
    Guid? folderId,
    string name,
    Guid? excludeScriptId,
    CancellationToken cancellationToken) =>
    appDb.ScriptDefinitions.AnyAsync(
      x =>
        x.TenantId == tenantId &&
        x.FolderId == folderId &&
        x.Name == name &&
        (excludeScriptId == null || x.Id != excludeScriptId),
      cancellationToken);

  private ObjectResult? Validate(string name, string? description, string content)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      return Problem(
        detail: "A script needs a name.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (name.Length > ScriptDefinition.MaxNameLength)
    {
      return Problem(
        detail: $"A script name may be at most {ScriptDefinition.MaxNameLength} characters.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (description?.Length > ScriptDefinition.MaxDescriptionLength)
    {
      return Problem(
        detail: $"A script description may be at most {ScriptDefinition.MaxDescriptionLength} characters.",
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

    if (content.Length > ScriptDefinition.MaxContentLength)
    {
      return Problem(
        detail: $"A script body may be at most {ScriptDefinition.MaxContentLength} characters.",
        title: "Script too large",
        statusCode: StatusCodes.Status400BadRequest);
    }

    return null;
  }
}
