using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Web.Server.Authn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControlR.Web.Server.Api.Agent;

/// <summary>
/// Accepts a finished background script result from the device that ran it. The caller proves it is the
/// device by signing the request, and the body must name that same device. The row is written here, so a
/// 200 means the result is stored rather than queued.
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
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
  public async Task<IActionResult> Upload(
    [FromBody] ScriptResultRequestDto request,
    CancellationToken cancellationToken)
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

    // A result describes a finished attempt that the device itself observed. Accepting anything else would
    // let an upload reopen a row, store a status no query matches, or claim a server-assigned outcome. A
    // body that omits status binds to Succeeded, which is zero, so the list has to be the four the agent
    // is allowed to report rather than a denial of the two it is not.
    if (request.Status is not (ScriptRunResultStatus.Succeeded or ScriptRunResultStatus.Failed
      or ScriptRunResultStatus.TimedOut or ScriptRunResultStatus.Expired))
    {
      return BadRequest();
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    // A row the tick already timed out is still writable. The tick only inferred a timeout from silence,
    // and the agent's report says what actually happened, which may be that the job expired in the queue
    // and never ran. Succeeded and Failed stay closed, so a duplicate cannot rewrite a real outcome.
    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        x.RunId == request.RunId &&
        x.DeviceId == request.DeviceId &&
        x.TenantId == tenantId &&
        (x.Status == ScriptRunResultStatus.Pending ||
         x.Status == ScriptRunResultStatus.Dispatched ||
         x.Status == ScriptRunResultStatus.TimedOut))
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.Status, request.Status)
          .SetProperty(x => x.ExitCode, request.ExitCode)
          .SetProperty(x => x.Stdout, request.Stdout)
          .SetProperty(x => x.StdoutTruncated, request.StdoutTruncated)
          .SetProperty(x => x.Stderr, request.Stderr)
          .SetProperty(x => x.StderrTruncated, request.StderrTruncated)
          .SetProperty(x => x.FinishedAt, DateTimeOffset.UtcNow),
        cancellationToken);

    if (rows == 0)
    {
      // Nothing is waiting on this result. The agent drops a spooled copy on 404 rather than retrying it
      // for the life of the process.
      return NotFound();
    }

    return Ok();
  }
}
