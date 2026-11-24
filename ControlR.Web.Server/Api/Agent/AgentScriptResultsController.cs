using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Web.Server.Authn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Accepts a finished background script result from the device that ran it. The caller proves it is the
/// device by signing the request, and the result is accepted only for a dispatch the server actually made
/// to that device in its own tenant. The row is written here before the response, so an acknowledged
/// result is durable and the agent can drop its spooled copy.
/// </summary>
[Route(HttpConstants.Agent.ScriptResultsEndpoint)]
[ApiController]
[AgentSignatureAuthorize]
[EndpointGroupName(OpenApiConstants.InternalGroupName)]
public class AgentScriptResultsController(
  IDbContextFactory<AppDb> dbContextFactory,
  ILogger<AgentScriptResultsController> logger) : ControllerBase
{
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<AgentScriptResultsController> _logger = logger;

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

    row.ExitCode = request.ExitCode;
    row.Stdout = request.Stdout;
    row.StdoutTruncated = request.StdoutTruncated;
    row.Stderr = request.Stderr;
    row.StderrTruncated = request.StderrTruncated;
    row.TimedOut = request.TimedOut;
    row.Reason = null;
    row.FinishedAt = DateTimeOffset.UtcNow;
    row.Status = request.TimedOut ? ScriptRunResultStatus.TimedOut :
      request.ExitCode == 0 ? ScriptRunResultStatus.Succeeded :
      ScriptRunResultStatus.Failed;

    // Persisted before the 2xx so the agent can delete its spool without risking the result. The run's
    // aggregate counts are derived by the schedule sweep, not here, so a fleet finishing together does
    // not each recompute the whole run.
    await db.SaveChangesAsync(cancellationToken);

    return Ok();
  }
}
