using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;
using Microsoft.AspNetCore.Mvc;
using ControlR.Web.Server.Constants;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// Audit log inspection. The read audience is the union of two permissions, so the check runs in
/// the handler rather than as a policy. The list routes omit the before and after snapshots, and one
/// detail route returns a single entry with them.
/// </summary>
[Route(HttpConstants.V1.AuditLogsEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class AuditLogsController(
  AppDb appDb,
  IPermissionEvaluator permissionEvaluator) : ControllerBase
{
  private readonly AppDb _appDb = appDb;
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;

  [HttpGet]
  [ProducesResponseType<AuditLogsResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<AuditLogsResponseDto>> Get(
    [FromQuery] Guid tenantId,
    [FromQuery] AuditLogSearchQueryDto searchQuery,
    CancellationToken cancellationToken)
  {
    var principal = User.ToPrincipalDescriptor();
    if (principal is null)
    {
      return Problem(
        detail: "User principal not found.",
        statusCode: StatusCodes.Status400BadRequest,
        title: V1ProblemTitles.InvalidRequest);
    }

    var (canReadServer, canReadTenant) = await EvaluateReadAccess(principal, cancellationToken);

    if (!canReadServer && !canReadTenant)
    {
      return Forbid();
    }

    Guid scopedTenantId;
    if (canReadServer)
    {
      // Server-scoped readers hold server.audit-logs.read, which authorizes inspecting
      // any tenant. The required tenantId query parameter is the tenant they select.
      scopedTenantId = tenantId;
    }
    else
    {
      // Tenant-scoped readers see their own tenant only.
      if (!User.TryResolveTenantId(tenantId, out var callerTenantId))
      {
        return Forbid();
      }

      scopedTenantId = callerTenantId;
    }

    var query = ApplySearchFilters(
      _appDb.AuditLogs.AsNoTracking().Where(x => x.OwningTenantId == scopedTenantId),
      searchQuery);

    return Ok(await BuildResponse(query, searchQuery, cancellationToken));
  }

  /// <summary>
  /// One entry with its before and after snapshots. The list routes leave them out because a page
  /// of rows would otherwise carry every script body the page recorded, and the grid renders none
  /// of it. The row decides which tenant it belongs to, so a server reader reaches any entry and a
  /// tenant reader reaches only their own tenant's. An entry outside that reach reads as missing,
  /// so the route cannot be used to probe for ids in another tenant.
  /// </summary>
  [HttpGet("{auditLogId:guid}")]
  [ProducesResponseType<AuditLogDetailDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<AuditLogDetailDto>> GetDetail(
    [FromRoute] Guid auditLogId,
    CancellationToken cancellationToken)
  {
    var principal = User.ToPrincipalDescriptor();
    if (principal is null)
    {
      return Problem(
        detail: "User principal not found.",
        statusCode: StatusCodes.Status400BadRequest,
        title: V1ProblemTitles.InvalidRequest);
    }

    var (canReadServer, canReadTenant) = await EvaluateReadAccess(principal, cancellationToken);

    if (!canReadServer && !canReadTenant)
    {
      return Forbid();
    }

    var query = _appDb.AuditLogs.AsNoTracking().Where(x => x.Id == auditLogId);

    if (!canReadServer)
    {
      query = query.Where(x => x.OwningTenantId == principal.TenantId);
    }

    var entry = await query.FirstOrDefaultAsync(cancellationToken);

    return entry is null
      ? NotFound()
      : Ok(new AuditLogDetailDto(
        entry.Id,
        entry.ActionType,
        entry.ActorPrincipalType,
        entry.ActorPrincipalId,
        entry.TargetType,
        entry.TargetId,
        entry.OwningTenantId,
        entry.IpAddress,
        entry.CorrelationId,
        entry.CreatedAt,
        entry.BeforeJson,
        entry.AfterJson));
  }

  /// <summary>
  /// Lists server-scoped audit entries (OwningTenantId is null): server service-account edits,
  /// server administrator grants, and other changes that belong to no tenant. The route takes no
  /// tenantId, because the rows it serves have no tenant. It requires
  /// server.audit-logs.read, the Server-scope grant the catalog describes as covering all
  /// tenants including server-scoped entries, so both server service accounts and Server
  /// Administrator users reach it.
  /// </summary>
  [HttpGet("server")]
  [ProducesResponseType<AuditLogsResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<AuditLogsResponseDto>> GetServerScoped(
    [FromQuery] AuditLogSearchQueryDto searchQuery,
    CancellationToken cancellationToken)
  {
    var principal = User.ToPrincipalDescriptor();
    if (principal is null)
    {
      return Problem(
        detail: "User principal not found.",
        statusCode: StatusCodes.Status400BadRequest,
        title: V1ProblemTitles.InvalidRequest);
    }

    // The gate is the permission, not the principal kind. ServerScope grants this to server
    // service accounts and to Server Administrator users alike, and a tenant-bound holder of it
    // must still read the server-scoped rows it is documented to cover. A principal without the
    // permission is refused here, before any query runs.
    var (canReadServer, _) = await EvaluateReadAccess(principal, cancellationToken);

    if (!canReadServer)
    {
      return Forbid();
    }

    var query = ApplySearchFilters(
      _appDb.AuditLogs.AsNoTracking().Where(x => x.OwningTenantId == null),
      searchQuery);

    return Ok(await BuildResponse(query, searchQuery, cancellationToken));
  }

  private IQueryable<AuditLog> ApplySearchFilters(
    IQueryable<AuditLog> query,
    AuditLogSearchQueryDto searchQuery)
  {
    if (!string.IsNullOrWhiteSpace(searchQuery.ActionType))
    {
      query = query.Where(x => x.ActionType == searchQuery.ActionType);
    }

    if (!string.IsNullOrWhiteSpace(searchQuery.TargetType))
    {
      query = query.Where(x => x.TargetType == searchQuery.TargetType);
    }

    if (searchQuery.TargetId is { } targetId)
    {
      query = query.Where(x => x.TargetId == targetId);
    }

    if (!string.IsNullOrWhiteSpace(searchQuery.ActorType))
    {
      query = query.Where(x => x.ActorPrincipalType == searchQuery.ActorType);
    }

    if (!string.IsNullOrWhiteSpace(searchQuery.SearchText))
    {
      var trimmed = searchQuery.SearchText.Trim();

      // Exact GUID lookup when the query parses as a full UUID.
      if (Guid.TryParse(trimmed, out var parsedGuid))
      {
        query = query.Where(x =>
          x.ActorPrincipalId == parsedGuid ||
          x.TargetId == parsedGuid);
      }
      else if (_appDb.Database.IsRelational())
      {
        // Partial ID query: match against the canonical text form of the UUID,
        // case-insensitively (ILIKE). Escape LIKE wildcards so user input such as '%' or '_'
        // is matched literally instead of acting as a wildcard. The escape character must be
        // passed to ILIKE as well, or PostgreSQL treats the backslashes as inert.
        // ILIKE is PostgreSQL syntax. PostgreSQL is this application's only relational provider.
        var escaped = trimmed.EscapeLikePattern();
        query = query.Where(x =>
          (x.ActorPrincipalId != null && EF.Functions.ILike(x.ActorPrincipalId.Value.ToString(), $"%{escaped}%", PostgresQueryHelper.LikeEscapeCharacter)) ||
          (x.TargetId != null && EF.Functions.ILike(x.TargetId.Value.ToString(), $"%{escaped}%", PostgresQueryHelper.LikeEscapeCharacter)));
      }
      else
      {
        // The in-memory provider has no ILIKE translation. Compare lowercased text instead.
        query = query.Where(x =>
          (x.ActorPrincipalId != null && x.ActorPrincipalId.Value.ToString().Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)) ||
          (x.TargetId != null && x.TargetId.Value.ToString().Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)));
      }
    }

    if (searchQuery.From.HasValue)
    {
      query = query.Where(x => x.CreatedAt >= searchQuery.From.Value);
    }

    if (searchQuery.To.HasValue)
    {
      query = query.Where(x => x.CreatedAt <= searchQuery.To.Value);
    }

    return query;
  }

  private async Task<AuditLogsResponseDto> BuildResponse(
    IQueryable<AuditLog> query,
    AuditLogSearchQueryDto searchQuery,
    CancellationToken cancellationToken)
  {
    var totalItems = await query.CountAsync(cancellationToken);

    var clampedPageSize = Math.Clamp(searchQuery.PageSize, 1, DtoLimits.AuditLogMaxPageSize);
    // Clamp the page so the skip multiplication cannot overflow int (which would
    // produce a negative SQL OFFSET and fail the query).
    var clampedPage = Math.Clamp(searchQuery.Page, 0, int.MaxValue / clampedPageSize);
    var items = await query
      .OrderByDescending(x => x.CreatedAt)
      .Skip(clampedPage * clampedPageSize)
      .Take(clampedPageSize)
      .Select(x => new AuditLogDto(
        x.Id,
        x.ActionType,
        x.ActorPrincipalType,
        x.ActorPrincipalId,
        x.TargetType,
        x.TargetId,
        x.OwningTenantId,
        x.IpAddress,
        x.CreatedAt))
      .ToListAsync(cancellationToken);

    return new AuditLogsResponseDto
    {
      Items = items,
      TotalItems = totalItems
    };
  }

  private async Task<(bool CanReadServer, bool CanReadTenant)> EvaluateReadAccess(
    PrincipalDescriptor principal,
    CancellationToken cancellationToken)
  {
    var requestServer = new PermissionEvaluationRequest(
      PermissionNames.ServerAuditLogsRead,
      new ResourceDescriptor(PermissionScopeKind.Server));

    var requestTenant = principal.TenantId.HasValue
      ? new PermissionEvaluationRequest(
          PermissionNames.TenantAuditLogsRead,
          new ResourceDescriptor(
            PermissionScopeKind.Tenant,
            principal.TenantId.Value,
            principal.TenantId.Value))
      : null;

    PermissionEvaluationRequest[] requests = requestTenant is null
      ? [requestServer]
      : [requestServer, requestTenant];

    var decisions = await _permissionEvaluator.EvaluateBatch(
      principal,
      requests,
      cancellationToken);

    return (decisions[requestServer].Allowed, requestTenant is not null && decisions[requestTenant].Allowed);
  }
}
