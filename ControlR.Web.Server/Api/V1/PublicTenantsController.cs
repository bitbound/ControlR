using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// The tenant list an unauthenticated client reads to choose which tenant to connect to, so the Assist
/// app can offer a choice before anyone signs in. Exposes identifiers and display names and nothing else.
/// </summary>
[Route(HttpConstants.V1.PublicTenantsEndpoint)]
[ApiController]
[AllowAnonymous]
[OutputCache(Duration = 60)]
[ApiVersion(ApiVersions.V1)]
public class PublicTenantsController : ControllerBase
{
  [HttpGet]
  [EnableRateLimiting(AnonymousAuthRateLimitPolicy.PolicyName)]
  [ProducesResponseType<PublicTenantsResponseDto>(StatusCodes.Status200OK)]
  public async Task<ActionResult<PublicTenantsResponseDto>> Get(
    [FromServices] AppDb appDb,
    CancellationToken cancellationToken)
  {
    var tenants = await appDb.Tenants
      .AsNoTracking()
      .OrderBy(x => x.Name)
      .Select(x => new PublicTenantDto(x.Id, x.Name))
      .ToListAsync(cancellationToken);

    return Ok(new PublicTenantsResponseDto
    {
      Items = [.. tenants]
    });
  }
}
