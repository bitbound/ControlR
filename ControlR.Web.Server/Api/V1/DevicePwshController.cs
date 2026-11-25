using Asp.Versioning;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;
using ControlR.Web.Server.Constants;
using ControlR.Web.Server.Services.DeviceManagement;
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
  ILogger<DevicePwshController> logger) : ControllerBase
{
  private readonly IDevicePwshDispatcher _dispatcher = dispatcher;
  private readonly ILogger<DevicePwshController> _logger = logger;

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

  private ObjectResult InvalidRequest(string detail)
  {
    return Problem(
      detail: detail,
      statusCode: StatusCodes.Status400BadRequest,
      title: V1ProblemTitles.InvalidRequest);
  }

  private IActionResult MapFailure(
    DeviceOperationOutcome outcome,
    string unexpectedFailureDetail)
  {
    if (outcome.Failure is DeviceOperationFailure.None)
    {
      _logger.LogError(
        "A PowerShell execution operation reported success without a payload ({Outcome}).",
        outcome);

      return Problem(
        detail: "The remote device returned an unexpected response.",
        statusCode: StatusCodes.Status500InternalServerError,
        title: V1ProblemTitles.InternalServerError);
    }

    return outcome.Failure switch
    {
      DeviceOperationFailure.DeviceNotFound => Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: V1ProblemTitles.NotFound),
      DeviceOperationFailure.Forbidden => Forbid(),
      DeviceOperationFailure.DeviceOffline => Problem(
        detail: "Device is currently offline.",
        statusCode: StatusCodes.Status409Conflict,
        title: V1ProblemTitles.Conflict,
        extensions: new Dictionary<string, object?>
        {
          ["failureCode"] = OperationFailureCode.DeviceOffline,
        }),
      DeviceOperationFailure.RemoteFailure => MapRemoteFailure(outcome),
      DeviceOperationFailure.NoResponse => Problem(
        detail: "The device did not return a result.",
        statusCode: StatusCodes.Status502BadGateway,
        title: V1ProblemTitles.BadGateway),
      DeviceOperationFailure.Cancelled => Problem(
        detail: "The wait for the remote device was canceled.",
        statusCode: StatusCodes.Status408RequestTimeout,
        title: V1ProblemTitles.RequestTimedOut),
      DeviceOperationFailure.Unexpected => Problem(
        detail: unexpectedFailureDetail,
        statusCode: StatusCodes.Status500InternalServerError,
        title: V1ProblemTitles.InternalServerError),
      _ => throw new ArgumentOutOfRangeException(
        nameof(outcome),
        outcome.Failure,
        "Unrecognized device PowerShell execution failure condition."),
    };
  }

  private ObjectResult MapRemoteFailure(DeviceOperationOutcome outcome)
  {
    var statusCode = outcome.Code switch
    {
      OperationFailureCode.NotFound => StatusCodes.Status404NotFound,
      OperationFailureCode.PermissionDenied => StatusCodes.Status403Forbidden,
      OperationFailureCode.InvalidInput => StatusCodes.Status400BadRequest,
      OperationFailureCode.DeviceFailure => StatusCodes.Status502BadGateway,
      _ => StatusCodes.Status409Conflict,
    };

    return Problem(
      detail: outcome.Reason,
      statusCode: statusCode,
      title: V1ProblemTitles.ForStatusCode(statusCode),
      extensions: new Dictionary<string, object?> { ["failureCode"] = outcome.Code });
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
