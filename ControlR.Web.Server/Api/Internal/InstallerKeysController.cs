using ControlR.Web.Server.Services.AgentInstaller;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.Internal;

[Route(HttpConstants.Internal.InstallerKeysEndpoint)]
[ApiController]
[Authorize]
[EndpointGroupName(OpenApiConstants.InternalGroupName)]
public class InstallerKeysController(IAgentInstallerKeyManager installerKeyManager) : ControllerBase
{
  private readonly IAgentInstallerKeyManager _installerKeyManager = installerKeyManager;

  [HttpPost]
  [Authorize(Policy = PolicyNames.RequireInstallerKeySelfWrite)]
  [ApiDeprecated("/api/v1/installer-keys", Note = "The replacement requires TenantId in the request body.")]
  public async Task<ActionResult<InternalDtos.CreateInstallerKeyResponseDto>> Create(
      [FromBody] InternalDtos.CreateInstallerKeyRequestDto request)
  {
    if (!User.TryGetTenantId(out var tenantId) ||
        !User.TryGetUserId(out var creatorId))
    {
      return BadRequest("User tenant or id not found.");
    }

    var dto = await _installerKeyManager.CreateKey(
        tenantId,
        creatorId,
        InstallerKeyCreatorKind.User,
        request.AllowedUses,
        request.Expiration,
        request.FriendlyName);

    return Ok(dto);
  }

  [HttpDelete("{id:guid}")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyWrite)]
  [ApiDeprecated("/api/v1/installer-keys/{keyId}?tenantId=", Note = "The replacement requires tenantId as a query parameter.")]
  public async Task<IActionResult> Delete([FromRoute] Guid id)
  {
    if (!User.TryGetTenantId(out var tenantId))
    {
      return BadRequest("User tenant not found.");
    }

    var result = await _installerKeyManager.DeleteKey(id, User, tenantId, HttpContext.RequestAborted);
    return result.ToActionResult();
  }

  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyRead)]
  [ApiDeprecated("/api/v1/installer-keys?tenantId=", Note = "The replacement requires tenantId as a query parameter and returns an Items envelope.")]
  public async Task<ActionResult<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>> GetAll()
  {
    if (!User.TryGetTenantId(out var tenantId))
    {
      return BadRequest("User tenant not found.");
    }

    var result = await _installerKeyManager.GetAllKeys(tenantId, User, HttpContext.RequestAborted);
    return result.ToActionResult();
  }

  [HttpGet("usages/{keyId:guid}")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyRead)]
  [ApiDeprecated("/api/v1/installer-keys/{keyId}/usages?tenantId=", Note = "The replacement requires tenantId as a query parameter, returns an Items envelope, and pages. This route returns the whole retained window in one array.")]
  public async Task<ActionResult<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>> GetUsages([FromRoute] Guid keyId)
  {
    if (!User.TryGetTenantId(out var tenantId))
    {
      return BadRequest("User tenant not found.");
    }

    // This route has no paging parameters, so it keeps returning every retained row rather than
    // silently dropping all but the first page.
    var result = await _installerKeyManager.GetKeyUsages(
      keyId,
      User,
      tenantId,
      page: 0,
      pageSize: int.MaxValue,
      cancellationToken: HttpContext.RequestAborted);
    if (!result.IsSuccess)
    {
      return result.ToHttpResult().ToActionResult();
    }

    return Ok(result.Value.Items);
  }

  [HttpPut("rename")]
  [Authorize(Policy = PolicyNames.RequireInstallerKeyAnyWrite)]
  [ApiDeprecated("/api/v1/installer-keys/{keyId}?tenantId=", Note = "The replacement takes the key id in the route, tenantId as a query parameter, a body with only friendlyName, and returns 204.")]
  public async Task<IActionResult> Rename(
      [FromBody] InternalDtos.RenameInstallerKeyRequestDto request)
  {
    if (!User.TryGetTenantId(out var tenantId))
    {
      return BadRequest("User tenant not found.");
    }

    var result = await _installerKeyManager.RenameKey(request.Id, request.FriendlyName, User, tenantId, HttpContext.RequestAborted);
    return result.ToActionResult();
  }
}
