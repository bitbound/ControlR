using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Extensions.Dtos.V1;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// The folder tree a tenant organizes its scripts into. The tree is returned flat and assembled by the
/// client. A folder is only deletable while empty, so no delete silently takes scripts with it.
/// </summary>
[Route(HttpConstants.V1.ScriptFoldersEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class ScriptFoldersController : ControllerBase
{
  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
  [ProducesResponseType<ScriptFolderResponseDto>(StatusCodes.Status201Created)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<ActionResult<ScriptFolderResponseDto>> Create(
    [FromServices] AppDb appDb,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptFolderCreateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (ValidateName(request.Name) is { } validationProblem)
    {
      return validationProblem;
    }

    if (await ParentProblemAsync(appDb, resolvedTenantId, request.ParentId, null, cancellationToken) is { } parentProblem)
    {
      return parentProblem;
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.ParentId, request.Name, null, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    var folder = new ScriptFolder
    {
      TenantId = resolvedTenantId,
      Name = request.Name,
      ParentId = request.ParentId,
    };

    await appDb.ScriptFolders.AddAsync(folder, cancellationToken);
    await appDb.SaveChangesAsync(cancellationToken);

    return CreatedAtAction(
      nameof(GetAll),
      new { tenantId = resolvedTenantId },
      folder.ToV1ResponseDto());
  }

  [HttpDelete("{folderId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<IActionResult> Delete(
    [FromServices] AppDb appDb,
    [FromRoute] Guid folderId,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var folder = await appDb.ScriptFolders
      .FirstOrDefaultAsync(x => x.Id == folderId && x.TenantId == resolvedTenantId, cancellationToken);

    if (folder is null)
    {
      return NotFound();
    }

    var scriptCount = await appDb.ScriptDefinitions
      .CountAsync(x => x.TenantId == resolvedTenantId && x.FolderId == folderId, cancellationToken);

    var childCount = await appDb.ScriptFolders
      .CountAsync(x => x.TenantId == resolvedTenantId && x.ParentId == folderId, cancellationToken);

    if (scriptCount > 0 || childCount > 0)
    {
      return Problem(
        detail: $"Move or delete the {scriptCount} script(s) and {childCount} folder(s) inside '{folder.Name}' first.",
        title: "Folder not empty",
        statusCode: StatusCodes.Status409Conflict);
    }

    appDb.ScriptFolders.Remove(folder);
    await appDb.SaveChangesAsync(cancellationToken);

    return NoContent();
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireScriptsRead)]
  [ProducesResponseType<ScriptFoldersResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<ScriptFoldersResponseDto>> GetAll(
    [FromServices] AppDb appDb,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var items = await appDb.ScriptFolders
      .AsNoTracking()
      .Where(x => x.TenantId == resolvedTenantId)
      .OrderBy(x => x.Name)
      .Select(x => x.ToV1ResponseDto())
      .ToListAsync(cancellationToken);

    return Ok(new ScriptFoldersResponseDto { Items = items });
  }

  [HttpPut("{folderId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsWrite)]
  [ProducesResponseType<ScriptFolderResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<ActionResult<ScriptFolderResponseDto>> Update(
    [FromServices] AppDb appDb,
    [FromRoute] Guid folderId,
    [FromQuery] Guid tenantId,
    [FromBody] ScriptFolderUpdateRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (ValidateName(request.Name) is { } validationProblem)
    {
      return validationProblem;
    }

    var folder = await appDb.ScriptFolders
      .FirstOrDefaultAsync(x => x.Id == folderId && x.TenantId == resolvedTenantId, cancellationToken);

    if (folder is null)
    {
      return NotFound();
    }

    if (await ParentProblemAsync(appDb, resolvedTenantId, request.ParentId, folderId, cancellationToken) is { } parentProblem)
    {
      return parentProblem;
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.ParentId, request.Name, folderId, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    folder.Name = request.Name;
    folder.ParentId = request.ParentId;

    await appDb.SaveChangesAsync(cancellationToken);

    return Ok(folder.ToV1ResponseDto());
  }

  private ObjectResult NameConflict(string name) =>
    Problem(
      detail: $"A folder named '{name}' already exists here.",
      title: "Name in use",
      statusCode: StatusCodes.Status409Conflict);

  /// <summary>
  /// Rejects a parent that is missing, is the folder itself, or sits below it. Nothing in the schema
  /// stops a cycle, and a cycle would make the tree unloadable and send a recursive load into Postgres.
  /// </summary>
  private async Task<ObjectResult?> ParentProblemAsync(
    AppDb appDb,
    Guid tenantId,
    Guid? parentId,
    Guid? movingFolderId,
    CancellationToken cancellationToken)
  {
    if (parentId is not { } parent)
    {
      return null;
    }

    if (movingFolderId == parent)
    {
      return CycleProblem();
    }

    var folders = await appDb.ScriptFolders
      .AsNoTracking()
      .Where(x => x.TenantId == tenantId)
      .Select(x => new { x.Id, x.ParentId })
      .ToListAsync(cancellationToken);

    var parentIds = folders.ToDictionary(x => x.Id, x => x.ParentId);

    if (!parentIds.ContainsKey(parent))
    {
      return Problem(
        detail: $"Folder {parent} was not found for this tenant.",
        title: "Unknown folder",
        statusCode: StatusCodes.Status404NotFound);
    }

    var cursor = parentIds[parent];
    while (cursor is { } ancestor)
    {
      if (movingFolderId == ancestor)
      {
        return CycleProblem();
      }

      cursor = parentIds.GetValueOrDefault(ancestor);
    }

    return null;
  }

  private ObjectResult CycleProblem() =>
    Problem(
      detail: "A folder cannot be moved inside itself.",
      title: "Invalid move",
      statusCode: StatusCodes.Status409Conflict);

  private static Task<bool> IsNameTakenAsync(
    AppDb appDb,
    Guid tenantId,
    Guid? parentId,
    string name,
    Guid? excludeFolderId,
    CancellationToken cancellationToken) =>
    appDb.ScriptFolders.AnyAsync(
      x =>
        x.TenantId == tenantId &&
        x.ParentId == parentId &&
        x.Name == name &&
        (excludeFolderId == null || x.Id != excludeFolderId),
      cancellationToken);

  private ObjectResult? ValidateName(string name)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      return Problem(
        detail: "A folder needs a name.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    if (name.Length > ScriptFolder.MaxNameLength)
    {
      return Problem(
        detail: $"A folder name may be at most {ScriptFolder.MaxNameLength} characters.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    // The move picker shows folders as "Parent / Child" paths. A name carrying the separator
    // makes two different folders print identically, and the picker then moves to the wrong one.
    if (name.Contains('/', StringComparison.Ordinal))
    {
      return Problem(
        detail: "A folder name may not contain '/'.",
        title: "Invalid name",
        statusCode: StatusCodes.Status400BadRequest);
    }

    return null;
  }
}
