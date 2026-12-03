using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.AgentInstaller;
using Microsoft.AspNetCore.Mvc;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

namespace ControlR.Web.Server.Api.V1;

[Route(HttpConstants.V1.InstallerKeysEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class InstallerKeysController(IAgentInstallerKeyManager installerKeyManager) : ControllerBase
{
  private readonly IAgentInstallerKeyManager _installerKeyManager = installerKeyManager;

  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireInstallerKeySelfWrite)]
  [ProducesResponseType(typeof(V1Dtos.CreateInstallerKeyResponseDto), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<ActionResult<V1Dtos.CreateInstallerKeyResponseDto>> Create(
      [FromBody] CreateInstallerKeyRequestDto request)
  {
    if (!User.TryGetPrincipalId(out var creatorId))
    {
      return Forbid();
    }

    if (!User.TryResolveTenantId(request.TenantId, out var tenantId))
    {
      return Forbid();
    }

    var limitsResult = InstallerKeyCreatePolicy.ValidateLimits(request.KeyType, request.AllowedUses, request.Expiration);
    if (!limitsResult.IsSuccess)
    {
      return HttpResult.Fail<V1Dtos.CreateInstallerKeyResponseDto>(limitsResult.ErrorCode, limitsResult.Reason).ToActionResult();
    }

    var internalDto = await _installerKeyManager.CreateKey(
        tenantId,
        creatorId,
        User.GetCreatorKind(),
        request.KeyType,
        request.AllowedUses,
        request.Expiration,
        request.FriendlyName,
        revokeBlocksAuth: request.RevokeBlocksAuth,
        revokeAutoUninstalls: request.RevokeAutoUninstalls,
        autoDelete: request.AutoDelete);

    var dto = V1Dtos.CreateInstallerKeyResponseDto.From(internalDto);

    return Ok(dto);
  }

  [HttpDelete("{keyId:guid}")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<IActionResult> Delete(
      Guid keyId,
      [FromQuery] Guid tenantId,
      CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var result = await _installerKeyManager.DeleteKey(keyId, User, resolvedTenantId, cancellationToken);

    if (!result.IsSuccess)
    {
      return ToV1Failure(result);
    }

    return NoContent();
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyRead)]
  [ProducesResponseType<InstallerKeysResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<InstallerKeysResponseDto>> GetAll(
      [FromQuery] Guid tenantId,
      CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var result = await _installerKeyManager.GetAllKeys(resolvedTenantId, User, cancellationToken);

    if (!result.IsSuccess)
    {
      return ToV1Failure(result);
    }

    return Ok(new InstallerKeysResponseDto
    {
      Items = [.. result.Value.Select(ToV1Dto)]
    });
  }

  [HttpGet("{keyId:guid}/usages")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyRead)]
  [ProducesResponseType<InstallerKeyUsagesResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<IActionResult> GetUsages(
      Guid keyId,
      [FromQuery] Guid tenantId,
      CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var result = await _installerKeyManager.GetKeyUsages(keyId, User, resolvedTenantId, cancellationToken);

    if (!result.IsSuccess)
    {
      return ToV1Failure(result);
    }

    return Ok(new InstallerKeyUsagesResponseDto
    {
      Items = [.. result.Value.Select(ToV1Dto)]
    });
  }

  [HttpPut("{keyId:guid}")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<IActionResult> Rename(
      Guid keyId,
      [FromQuery] Guid tenantId,
      [FromBody] RenameInstallerKeyRequestDto request,
      CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var result = await _installerKeyManager.RenameKey(keyId, request.FriendlyName, User, resolvedTenantId, cancellationToken);

    if (!result.IsSuccess)
    {
      return ToV1Failure(result);
    }

    return NoContent();
  }

  [HttpPost("{keyId:guid}/revoke")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<IActionResult> Revoke(
      Guid keyId,
      [FromQuery] Guid tenantId,
      [FromBody] RevokeInstallerKeyRequestDto request,
      CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var result = await _installerKeyManager.RevokeKey(keyId, request.Reason, User, resolvedTenantId, cancellationToken);

    if (!result.IsSuccess)
    {
      return ToV1Failure(result);
    }

    return NoContent();
  }

  [HttpPost("{keyId:guid}/unrevoke")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyWrite)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  public async Task<IActionResult> Unrevoke(
      Guid keyId,
      [FromQuery] Guid tenantId,
      CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var result = await _installerKeyManager.UnrevokeKey(keyId, User, resolvedTenantId, cancellationToken);

    if (!result.IsSuccess)
    {
      return ToV1Failure(result);
    }

    return NoContent();
  }

  private static InstallerKeyDto ToV1Dto(InternalDtos.AgentInstallerKeyDto source)
  {
    return new InstallerKeyDto(
      source.Id,
      source.CreatorId,
      source.CreatorName,
      source.KeyType,
      source.CreatedAt,
      source.AllowedUses,
      source.Expiration,
      source.FriendlyName,
      source.UsageCount,
      source.RevokedAt,
      source.RevokedReason,
      RevokeBlocksAuth: source.RevokeBlocksAuth,
      RevokeAutoUninstalls: source.RevokeAutoUninstalls,
      AutoDelete: source.AutoDelete);
  }

  private static InstallerKeyUsageDto ToV1Dto(InternalDtos.AgentInstallerKeyUsageDto source)
  {
    return new InstallerKeyUsageDto(
      source.Id,
      source.DeviceId,
      source.Timestamp,
      source.RemoteIpAddress);
  }

  // Collapse creator-mismatch (403) into 404 so caller-supplied tenant ids cannot act as
  // an existence oracle against other tenants' keys.
  private static ActionResult ToV1Failure<T>(HttpResult<T> result) =>
    ToV1Failure(result.ToHttpResult());

  private static ActionResult ToV1Failure(HttpResult result)
  {
    return result.ErrorCode == HttpResultErrorCode.Forbidden
      ? new NotFoundResult()
      : result.ToActionResult();
  }
}
