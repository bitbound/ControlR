using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Services.Scripts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Accepts a finished background script result from the device that ran it. The caller proves it is the
/// device by signing the request, and the result is accepted only for a dispatch the server actually made
/// to that device in its own tenant. The endpoint validates and enqueues; the batch sink writes the rows.
/// </summary>
[Route(HttpConstants.Agent.ScriptResultsEndpoint)]
[ApiController]
[AgentSignatureAuthorize]
[EndpointGroupName(OpenApiConstants.InternalGroupName)]
public class AgentScriptResultsController(
  Channel<ScriptResultBatchItem> resultQueue,
  IDbContextFactory<AppDb> dbContextFactory,
  ILogger<AgentScriptResultsController> logger) : ControllerBase
{
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<AgentScriptResultsController> _logger = logger;
  private readonly Channel<ScriptResultBatchItem> _resultQueue = resultQueue;

  [HttpPost]
  [EnableRateLimiting(ScriptResultIntakeRateLimitPolicy.PolicyName)]
  [ScriptResultBodySize]
  [ProducesResponseType(StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status404NotFound)]
  [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
  public async Task<IActionResult> Upload([FromBody] ScriptResultRequestDto request, CancellationToken cancellationToken)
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

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var row = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(
        x => x.RunId == request.RunId && x.DeviceId == request.DeviceId,
        cancellationToken);

    // NotFound rather than Forbid so the endpoint cannot serve as an existence oracle for runs the device
    // was never targeted by. The execution id ties the result to the dispatch the server made.
    if (row is null || row.TenantId != tenantId || row.ExecutionId != request.ExecutionId)
    {
      return NotFound();
    }

    if (!_resultQueue.Writer.TryWrite(new ScriptResultBatchItem(request, tenantId)))
    {
      // Retryable, not a loss. The queue is full, so the agent's store-and-forward uploads again once the
      // sink catches up.
      return StatusCode(StatusCodes.Status429TooManyRequests);
    }

    return Ok();
  }
}
