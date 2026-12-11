using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Services.AgentInstaller;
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

    // Postgres rejects NUL in text (SQLSTATE 22021), and the 500 that raises would retry the same upload until the run expires.
    var stdout = request.Stdout.Replace("\0", string.Empty);
    var stderr = request.Stderr.Replace("\0", string.Empty);

    // Only an outcome the device itself observed. Anything else would reopen a row, store a status no
    // query matches, or claim a server-assigned outcome.
    if (request.Status is not (ScriptRunResultStatus.Succeeded or ScriptRunResultStatus.Failed
      or ScriptRunResultStatus.TimedOut or ScriptRunResultStatus.Expired))
    {
      return BadRequest();
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    // The signature proves the device, not its installer key, so a device whose key was revoked under a
    // blocking rule is refused here too; otherwise it could overwrite the rows the pull already closed.
    var installerKeyId = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == deviceId && x.TenantId == tenantId)
      .Select(x => x.AgentInstallerKeyId)
      .FirstOrDefaultAsync(cancellationToken);

    if (installerKeyId is { } keyId &&
      await db.AgentInstallerKeys
        .IgnoreQueryFilters()
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == keyId, cancellationToken) is { } installerKey &&
      InstallerKeyRevocationPolicy.BlocksAgents(installerKey))
    {
      _logger.LogInformation(
        "Script result from device {DeviceId} refused: installer key {KeyId} is revoked.",
        deviceId,
        keyId);
      return Forbid();
    }

    var finishedAt = _timeProvider.GetUtcNow();

    // A waiting row, a row the server timed out or cancelled, or a pull-time denial of a row that had a
    // deadline is still writable, because the agent's report says what actually happened. An observed
    // success or failure and a creation-time denial (no deadline, never dispatched) stay closed.
    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x =>
        x.RunId == request.RunId &&
        x.DeviceId == request.DeviceId &&
        x.TenantId == tenantId &&
        (x.Status == ScriptRunResultStatus.Created ||
         x.Status == ScriptRunResultStatus.Dispatched ||
         x.Status == ScriptRunResultStatus.TimedOut ||
         x.Status == ScriptRunResultStatus.Cancelled ||
         (x.Status == ScriptRunResultStatus.Unauthorized && x.Deadline != null)))
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.Status, request.Status)
            .SetProperty(x => x.ExitCode, request.ExitCode)
            .SetProperty(x => x.Stdout, stdout)
            .SetProperty(x => x.StdoutTruncated, request.StdoutTruncated)
            .SetProperty(x => x.Stderr, stderr)
            .SetProperty(x => x.StderrTruncated, request.StderrTruncated)
            .SetProperty(x => x.FinishedAt, finishedAt)
            .SetProperty(x => x.Reason, (string?)null),
          cancellationToken),
        entity =>
        {
          entity.Status = request.Status;
          entity.ExitCode = request.ExitCode;
          entity.Stdout = stdout;
          entity.StdoutTruncated = request.StdoutTruncated;
          entity.Stderr = stderr;
          entity.StderrTruncated = request.StderrTruncated;
          entity.FinishedAt = finishedAt;
          entity.Reason = null;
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
