using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Services.Scripts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Accepts a finished background script result from the device that ran it. The caller proves it is the
/// device by signing the request, and the body must name that same device. The endpoint only enqueues.
/// The batch sink checks each result against the dispatch the server made and writes the rows.
/// </summary>
[Route(HttpConstants.Agent.ScriptResultsEndpoint)]
[ApiController]
[AgentSignatureAuthorize]
[EndpointGroupName(OpenApiConstants.InternalGroupName)]
public class AgentScriptResultsController(
  Channel<ScriptResultBatchItem> resultQueue,
  ILogger<AgentScriptResultsController> logger) : ControllerBase
{
  private readonly ILogger<AgentScriptResultsController> _logger = logger;
  private readonly Channel<ScriptResultBatchItem> _resultQueue = resultQueue;

  [HttpPost]
  [EnableRateLimiting(ScriptResultIntakeRateLimitPolicy.PolicyName)]
  [ScriptResultBodySize]
  [ProducesResponseType(StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
  public IActionResult Upload([FromBody] ScriptResultRequestDto request)
  {
    if (!User.TryGetTenantId(out var tenantId) || !User.TryGetPrincipalId(out var deviceId))
    {
      return Unauthorized();
    }

    // The signature proves the calling device. A body naming a different device is a forged result.
    if (request.DeviceId != deviceId)
    {
      _logger.LogWarning(
        "Rejected script result signed by device {AuthenticatedDeviceId} but naming device {BodyDeviceId}.",
        deviceId, request.DeviceId);
      return Forbid();
    }

    // The contract carries both streams as non-nullable, but an explicit JSON null still binds. Refuse
    // it rather than storing a null the rest of the pipeline does not expect.
    if (request.Stdout is null || request.Stderr is null)
    {
      return BadRequest();
    }

    if (!_resultQueue.Writer.TryWrite(new ScriptResultBatchItem(request, tenantId)))
    {
      // Retryable, not a loss. The result is spooled on the agent's disk, so a full queue only delays it
      // until the retry worker uploads again.
      return StatusCode(StatusCodes.Status429TooManyRequests);
    }

    return Ok();
  }
}
