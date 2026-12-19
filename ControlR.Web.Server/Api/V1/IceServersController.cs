using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;
using ControlR.Web.Server.Services.WebRtc;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// ICE servers for a WebRTC session. TURN credentials are minted per call and expire on their
/// own, so the response is served no-store and the route is rate-limited per principal.
/// </summary>
[Route(HttpConstants.V1.IceServersEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class IceServersController(
  IIceServerProvider iceServerProvider) : ControllerBase
{
  private readonly IIceServerProvider _iceServerProvider = iceServerProvider;

  [HttpGet]
  [EnableRateLimiting(IceServersRateLimitPolicy.PolicyName)]
  [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
  [ProducesResponseType<IceServersResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  public async Task<ActionResult<IceServersResponseDto>> Get(CancellationToken cancellationToken)
  {
    var servers = await _iceServerProvider.GetIceServers(cancellationToken);
    return new IceServersResponseDto([
      .. servers.Select(server => new IceServerDto(server.Urls, server.Username, server.Credential)),
    ]);
  }
}
