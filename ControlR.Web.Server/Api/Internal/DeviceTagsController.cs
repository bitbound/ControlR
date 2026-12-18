using Microsoft.AspNetCore.Mvc;

using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization.Capabilities;
namespace ControlR.Web.Server.Api.Internal;

[Route(HttpConstants.Internal.DeviceTagsEndpoint)]
[ApiController]
[Authorize]
[EndpointGroupName(OpenApiConstants.InternalGroupName)]
public class DeviceTagsController : ControllerBase
{
  [HttpPost]
  [ApiDeprecated("/api/v1/device-tags?tenantId=", Note = "The replacement requires tenantId as a query parameter.")]
  public async Task<IActionResult> AddTag(
    [FromServices] AppDb appDb,
    [FromServices] IAuthorizationService authorizationService,
    [FromServices] IScriptReachGate scriptReach,
    [FromBody] InternalDtos.DeviceTagAddRequestDto dto,
    CancellationToken cancellationToken)
  {
    if (!User.TryGetTenantId(out var tenantId))
    {
      return Unauthorized();
    }

    var device = await appDb.Devices
      .Include(x => x.Tags)
      .FirstOrDefaultAsync(x => x.Id == dto.DeviceId && x.TenantId == tenantId, cancellationToken);

    if (device is null)
    {
      return NotFound("Device not found.");
    }

    var authResult = await authorizationService.AuthorizeAsync(User, device, DeviceResourcePolicies.TagsWrite);
    if (!authResult.Succeeded)
    {
      return Forbid();
    }

    var tag = await appDb.Tags.FirstOrDefaultAsync(x => x.Id == dto.TagId && x.TenantId == tenantId, cancellationToken);

    if (tag is null)
    {
      return NotFound("Tag not found.");
    }

    if (User.ToPrincipalDescriptor() is not { } actor)
    {
      return BadRequest("User ID not found.");
    }

    var reachResult = await scriptReach.RequireReachForExposure(
      actor,
      tenantId,
      new ScriptReachExposure(ScriptScheduleTargetKind.Tag, tag.Id),
      [device.Id],
      cancellationToken);
    if (!reachResult.IsSuccess)
    {
      return reachResult.ToActionResult();
    }

    device.Tags ??= [];
    device.Tags.Add(tag);
    await appDb.SaveChangesAsync(cancellationToken);

    return NoContent();
  }

  [HttpDelete("{deviceId:guid}/{tagId:guid}")]
  [ApiDeprecated("/api/v1/device-tags/{deviceId}/{tagId}?tenantId=", Note = "The replacement requires tenantId as a query parameter.")]
  public async Task<ActionResult<InternalDtos.TagResponseDto>> RemoveTag(
    [FromServices] AppDb appDb,
    [FromServices] IAuthorizationService authorizationService,
    [FromRoute] Guid deviceId,
    [FromRoute] Guid tagId)
  {
    if (!User.TryGetTenantId(out var tenantId))
    {
      return Unauthorized();
    }

    var device = await appDb.Devices
      .Include(x => x.Tags)
      .FirstOrDefaultAsync(x => x.Id == deviceId && x.TenantId == tenantId);

    if (device is null)
    {
      return NotFound("Device not found.");
    }

    var authResult = await authorizationService.AuthorizeAsync(User, device, DeviceResourcePolicies.TagsWrite);
    if (!authResult.Succeeded)
    {
      return Forbid();
    }

    device.Tags ??= [];
    var tag = device.Tags.Find(x => x.Id == tagId);
    if (tag is null)
    {
      return NotFound("Tag not found on device.");
    }
    device.Tags.Remove(tag);
    await appDb.SaveChangesAsync();

    return NoContent();
  }
}