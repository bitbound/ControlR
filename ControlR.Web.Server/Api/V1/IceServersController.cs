using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;
using ControlR.Web.Server.Services.WebRtc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// ICE servers for a WebRTC session. TURN credentials are minted per call and expire on their
/// own, so the response is never cached.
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
