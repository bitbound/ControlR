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
  TimeProvider timeProvider,
  ILogger<AgentScriptResultsController> logger) : ControllerBase
{
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<AgentScriptResultsController> _logger = logger;
  private readonly TimeProvider _timeProvider = timeProvider;

  [HttpPost]
  [EnableRateLimiting(ScriptResultIntakeRateLimitPolicy.PolicyName)]
  [ScriptResultBodySize]
  [ProducesResponseType(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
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

    // Both streams are non-nullable on the contract, but an explicit JSON null still binds.
    if (request.Stdout is null || request.Stderr is null)
    {
      return BadRequest();
    }

    // Oversized device text would be rejected by the bounded columns as a 500; these return the contract's 400.
    if (request.Command?.Length > DtoLimits.ScriptContentMaxLength ||
      request.Stdout.Length > DtoLimits.ScriptResultOutputMaxLength ||
      request.Stderr.Length > DtoLimits.ScriptResultOutputMaxLength)
    {
      return BadRequest();
    }

    // Only an outcome the device itself observed. Anything else would reopen a row, store a status no
    // query matches, or claim a server-assigned outcome.
    if (request.Status is not (ScriptRunResultStatus.Succeeded or ScriptRunResultStatus.Failed
      or ScriptRunResultStatus.TimedOut or ScriptRunResultStatus.Expired))
    {
      return BadRequest();
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var finishedAt = _timeProvider.GetUtcNow();

    // A waiting row, a row the server timed out, or a pull-time denial of a row that had a deadline is
    // still writable, because the agent's report says what actually happened. An observed success or
    // failure and a creation-time denial (no deadline, never dispatched) stay closed.
    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        x.RunId == request.RunId &&
        x.DeviceId == request.DeviceId &&
        x.TenantId == tenantId &&
        (x.Status == ScriptRunResultStatus.Created ||
         x.Status == ScriptRunResultStatus.Dispatched ||
         x.Status == ScriptRunResultStatus.TimedOut ||
         (x.Status == ScriptRunResultStatus.Unauthorized && x.Deadline != null)))
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.Status, request.Status)
            .SetProperty(x => x.ExitCode, request.ExitCode)
            .SetProperty(x => x.Stdout, request.Stdout)
            .SetProperty(x => x.StdoutTruncated, request.StdoutTruncated)
            .SetProperty(x => x.Stderr, request.Stderr)
            .SetProperty(x => x.StderrTruncated, request.StderrTruncated)
            .SetProperty(x => x.FinishedAt, finishedAt)
            .SetProperty(x => x.Reason, (string?)null)
            .SetProperty(x => x.ScriptContent, request.Command)
            .SetProperty(x => x.TimeoutSeconds, request.TimeoutSeconds),
          cancellationToken),
        entity =>
        {
          entity.Status = request.Status;
          entity.ExitCode = request.ExitCode;
          entity.Stdout = request.Stdout;
          entity.StdoutTruncated = request.StdoutTruncated;
          entity.Stderr = request.Stderr;
          entity.StderrTruncated = request.StderrTruncated;
          entity.FinishedAt = finishedAt;
          entity.Reason = null;
          entity.ScriptContent = request.Command;
          entity.TimeoutSeconds = request.TimeoutSeconds;
        },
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
