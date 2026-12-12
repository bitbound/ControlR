using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;
using ControlR.Web.Server.Services.Pwsh;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// Runs one PowerShell command on a connected device and returns its exit code and captured output.
/// </summary>
[Route(HttpConstants.V1.DevicesEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class DevicePwshController(
  IDevicePwshDispatcher dispatcher,
  ILogger<DevicePwshController> logger) : DeviceOperationControllerBase(logger)
{
  private readonly IDevicePwshDispatcher _dispatcher = dispatcher;

  /// <summary>
  /// Runs <c>command</c> to completion on <paramref name="deviceId"/>. A command that runs but reports
  /// errors is answered 200, with its text in <c>stderr</c> and a non-zero <c>exitCode</c>. A command
  /// that outlives <c>timeoutSeconds</c> is answered 200 with <c>timedOut</c> set.
  /// </summary>
  [HttpPost("{deviceId:guid}/pwsh")]
  [ProducesResponseType<PwshExecutionResponseDto>(StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status408RequestTimeout, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway, "application/problem+json")]
  public async Task<IActionResult> RunPwsh(
    [FromRoute] Guid deviceId,
    [FromQuery] Guid tenantId,
    [FromBody] PwshExecutionRequestDto request,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    if (string.IsNullOrWhiteSpace(request.Command))
    {
      return InvalidRequest("A command is required.");
    }

    if (request.TimeoutSeconds < DtoLimits.PwshCommandTimeoutSecondsMin ||
        request.TimeoutSeconds > DtoLimits.PwshCommandTimeoutSecondsMax)
    {
      return InvalidRequest(
        $"Timeout seconds must be between {DtoLimits.PwshCommandTimeoutSecondsMin} and " +
        $"{DtoLimits.PwshCommandTimeoutSecondsMax}.");
    }

    var outcome = await _dispatcher.Execute(
      User,
      deviceId,
      request.Command,
      request.TimeoutSeconds,
      cancellationToken,
      resolvedTenantId);

    if (outcome is not { Succeeded: true, Value: { } result })
    {
      return MapFailure(outcome, "An error occurred while executing the PowerShell command.");
    }

    return Ok(ToV1Dto(result));
  }

  private PwshExecutionResponseDto ToV1Dto(PwshExecuteResponseDto source)
  {
    return new(
      source.ExitCode,
      source.Stdout,
      source.StdoutTruncated,
      source.Stderr,
      source.StderrTruncated,
      source.TimedOut);
  }
}
