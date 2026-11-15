using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Extensions.Dtos.V1;
using ControlR.Web.Server.Services.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// The folder trees a tenant organizes its scripts into: the shared tenant library and each user's
/// personal library. The tree is returned flat and assembled by the client. A folder is only
/// deletable while empty, so no delete silently takes scripts with it.
/// </summary>
[Route(HttpConstants.V1.ScriptFoldersEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class ScriptFoldersController(
  IPermissionEvaluator permissionEvaluator,
  IResourceDescriptorFactory resourceFactory) : ControllerBase
{
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;

  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyWrite)]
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

    var (parentProblem, parentOwner) = await ParentProblemAsync(appDb, resolvedTenantId, request.ParentId, null, cancellationToken);
    if (parentProblem is not null)
    {
      return parentProblem;
    }

    // A nested folder inherits its parent's library. At the root the Personal flag chooses, and a
    // personal root needs a user to own it.
    Guid? ownerId;
    if (request.ParentId is not null)
    {
      ownerId = parentOwner;
    }
    else if (request.Personal)
    {
      if (!User.TryGetUserId(out var personalOwnerId))
      {
        return Forbid();
      }

      ownerId = personalOwnerId;
    }
    else
    {
      ownerId = null;
    }

    if (!await CanMutateAsync(resolvedTenantId, ownerId, PermissionNames.TenantScriptsWrite, cancellationToken))
    {
      return Forbid();
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.ParentId, ownerId, request.Name, null, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    var folder = new ScriptFolder
    {
      TenantId = resolvedTenantId,
      Name = request.Name,
      ParentId = request.ParentId,
      OwnerUserId = ownerId,
    };

    await appDb.ScriptFolders.AddAsync(folder, cancellationToken);

    // The name pre-check and the save are not atomic; the unique index turns a lost race into a
    // DbUpdateException. Confirm it as a conflict rather than leaking a 500.
    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptFolder>(
      x => x.TenantId == resolvedTenantId && x.ParentId == request.ParentId && x.OwnerUserId == ownerId && x.Name == request.Name,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return NameConflict(request.Name);
    }

    return CreatedAtAction(
      nameof(GetAll),
      new { tenantId = resolvedTenantId },
      folder.ToV1ResponseDto());
  }

  [HttpDelete("{folderId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyDelete)]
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

    if (!await CanMutateAsync(resolvedTenantId, folder.OwnerUserId, PermissionNames.TenantScriptsDelete, cancellationToken))
    {
      return Forbid();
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

    // The emptiness pre-check and the delete are not atomic; a script or child added in between
    // makes the foreign keys refuse the delete. Confirm that as a conflict, not a 500.
    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptFolder>(
      x => x.Id == folderId && (x.Scripts.Any() || x.Children.Any()),
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return Problem(
        detail: $"'{folder.Name}' is no longer empty.",
        title: "Folder not empty",
        statusCode: StatusCodes.Status409Conflict);
    }

    return NoContent();
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyRead)]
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

    var access = await GetReadAccessAsync(resolvedTenantId, cancellationToken);
    var callerId = User.TryGetUserId(out var userId) ? userId : Guid.Empty;

    var items = await appDb.ScriptFolders
      .AsNoTracking()
      .Where(x => x.TenantId == resolvedTenantId)
      .Where(x =>
        (x.OwnerUserId == null && access.Tenant) ||
        (x.OwnerUserId == callerId && access.Own) ||
        (x.OwnerUserId != null && x.OwnerUserId != callerId && access.Others))
      .OrderBy(x => x.Name)
      .Select(x => x.ToV1ResponseDto())
      .ToListAsync(cancellationToken);

    return Ok(new ScriptFoldersResponseDto { Items = items });
  }

  [HttpPut("{folderId:guid}")]
  [Authorize(Policy = PolicyNames.RequireScriptsAnyWrite)]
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

    if (!await CanMutateAsync(resolvedTenantId, folder.OwnerUserId, PermissionNames.TenantScriptsWrite, cancellationToken))
    {
      return Forbid();
    }

    var (parentProblem, parentOwner) = await ParentProblemAsync(appDb, resolvedTenantId, request.ParentId, folderId, cancellationToken);
    if (parentProblem is not null)
    {
      return parentProblem;
    }

    // A folder stays in its library; a move may not carry it under a parent owned by someone else
    // or into the tenant tree.
    if (request.ParentId is not null && parentOwner != folder.OwnerUserId)
    {
      return OwnerMismatchProblem();
    }

    if (await IsNameTakenAsync(appDb, resolvedTenantId, request.ParentId, folder.OwnerUserId, request.Name, folderId, cancellationToken))
    {
      return NameConflict(request.Name);
    }

    folder.Name = request.Name;
    folder.ParentId = request.ParentId;

    var saveResult = await appDb.SaveChangesOrConfirmConflictAsync<ScriptFolder>(
      x => x.TenantId == resolvedTenantId && x.ParentId == request.ParentId && x.OwnerUserId == folder.OwnerUserId && x.Name == request.Name && x.Id != folderId,
      cancellationToken);

    if (saveResult == SaveChangesResult.ConflictDetected)
    {
      return NameConflict(request.Name);
    }

    return Ok(folder.ToV1ResponseDto());
  }

  private ObjectResult NameConflict(string name) =>
    Problem(
      detail: $"A folder named '{name}' already exists here.",
      title: "Name in use",
      statusCode: StatusCodes.Status409Conflict);

  private ObjectResult OwnerMismatchProblem() =>
    Problem(
      detail: "A folder cannot move under a parent owned by a different library.",
      title: "Invalid move",
      statusCode: StatusCodes.Status409Conflict);

  /// <summary>
  /// Rejects a parent that is missing, is the folder itself, or sits below it, and reports the
  /// parent's owner so the caller can keep the folder in its library. Nothing in the schema stops a
  /// cycle, and a cycle would make the tree unloadable and send a recursive load into Postgres.
  /// </summary>
  private async Task<(ObjectResult? Problem, Guid? ParentOwner)> ParentProblemAsync(
    AppDb appDb,
    Guid tenantId,
    Guid? parentId,
    Guid? movingFolderId,
    CancellationToken cancellationToken)
  {
    if (parentId is not { } parent)
    {
      return (null, null);
    }

    if (movingFolderId == parent)
    {
      return (CycleProblem(), null);
    }

    var folders = await appDb.ScriptFolders
      .AsNoTracking()
      .Where(x => x.TenantId == tenantId)
      .Select(x => new { x.Id, x.ParentId, x.OwnerUserId })
      .ToListAsync(cancellationToken);

    var nodes = folders.ToDictionary(x => x.Id, x => (x.ParentId, x.OwnerUserId));

    if (!nodes.TryGetValue(parent, out var parentNode))
    {
      return (Problem(
        detail: $"Folder {parent} was not found for this tenant.",
        title: "Unknown folder",
        statusCode: StatusCodes.Status404NotFound), null);
    }

    var visited = new HashSet<Guid>();
    var cursor = parentNode.ParentId;
    while (cursor is { } ancestor)
    {
      cancellationToken.ThrowIfCancellationRequested();

      if (movingFolderId == ancestor)
      {
        return (CycleProblem(), null);
      }

      // Nothing in the schema stops a cycle, so a malformed tree must terminate the walk rather
      // than spin on a request thread forever.
      if (!visited.Add(ancestor))
      {
        return (CycleProblem(), null);
      }

      cursor = nodes.TryGetValue(ancestor, out var ancestorNode) ? ancestorNode.ParentId : null;
    }

    return (null, parentNode.OwnerUserId);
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
    Guid? ownerId,
    string name,
    Guid? excludeFolderId,
    CancellationToken cancellationToken) =>
    appDb.ScriptFolders.AnyAsync(
      x =>
        x.TenantId == tenantId &&
        x.ParentId == parentId &&
        x.OwnerUserId == ownerId &&
        x.Name == name &&
        (excludeFolderId == null || x.Id != excludeFolderId),
      cancellationToken);

  /// <summary>
  /// Which libraries the caller may read. Server principals reach every library by their
  /// cross-tenant contract; tenant principals need the matching permission for each.
  /// </summary>
  private async Task<ReadAccess> GetReadAccessAsync(Guid tenantId, CancellationToken cancellationToken)
  {
    if (User.IsServerPrincipal())
    {
      return new ReadAccess(true, true, true);
    }

    if (User.ToPrincipalDescriptor() is not { } principal)
    {
      return new ReadAccess(false, false, false);
    }

    var decisions = await _permissionEvaluator.EvaluateMany(
      principal,
      [PermissionNames.TenantScriptsRead, PermissionNames.TenantScriptsSelfWrite, PermissionNames.TenantScriptsOthersRead],
      _resourceFactory.CreateTenant(tenantId),
      cancellationToken);

    return new ReadAccess(
      decisions[PermissionNames.TenantScriptsRead].Allowed,
      decisions[PermissionNames.TenantScriptsSelfWrite].Allowed,
      decisions[PermissionNames.TenantScriptsOthersRead].Allowed);
  }

  /// <summary>
  /// Whether the caller may mutate a row in the given library. Tenant rows need the tenant
  /// permission, the caller's own personal rows need self-write, and nobody may mutate another
  /// user's personal library.
  /// </summary>
  private async Task<bool> CanMutateAsync(
    Guid tenantId,
    Guid? ownerId,
    string tenantPermission,
    CancellationToken cancellationToken)
  {
    if (ownerId is not null)
    {
      var callerId = User.TryGetUserId(out var userId) ? userId : Guid.Empty;
      if (ownerId != callerId)
      {
        return false;
      }

      return await HasTenantPermissionAsync(tenantId, PermissionNames.TenantScriptsSelfWrite, cancellationToken);
    }

    return await HasTenantPermissionAsync(tenantId, tenantPermission, cancellationToken);
  }

  private async Task<bool> HasTenantPermissionAsync(Guid tenantId, string permissionName, CancellationToken cancellationToken)
  {
    if (User.IsServerPrincipal())
    {
      return true;
    }

    if (User.ToPrincipalDescriptor() is not { } principal)
    {
      return false;
    }

    var decision = await _permissionEvaluator.Evaluate(
      principal,
      permissionName,
      _resourceFactory.CreateTenant(tenantId),
      cancellationToken);

    return decision.Allowed;
  }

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

  private sealed record ReadAccess(bool Tenant, bool Own, bool Others);
}