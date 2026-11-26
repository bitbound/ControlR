using ControlR.Web.Server.Constants;
using ControlR.Web.Server.Services.DeviceManagement;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api;

/// <summary>
/// The shared response shape for endpoints that relay one command to a connected agent. Every failure
/// they answer with is derived from a <see cref="DeviceOperationOutcome"/>, so the status mapping lives
/// here rather than in each controller.
/// </summary>
public abstract class DeviceOperationControllerBase(ILogger logger) : ControllerBase
{
  private readonly ILogger _logger = logger;

  /// <summary>
  /// A request this endpoint will not act on. The detail names the offending part, because the title
  /// already says the request was invalid.
  /// </summary>
  protected ObjectResult InvalidRequest(string detail)
  {
    return Problem(
      detail: detail,
      statusCode: StatusCodes.Status400BadRequest,
      title: V1ProblemTitles.InvalidRequest);
  }

  /// <summary>
  /// The one place an operation's condition becomes a status.
  /// </summary>
  protected IActionResult MapFailure(DeviceOperationOutcome outcome, string unexpectedFailureDetail)
  {
    if (outcome.Failure is DeviceOperationFailure.None)
    {
      // Reported success but carried no payload, which none of the payload-carrying operations do.
      // Reaching here is a bug in this server rather than a device fault, so the detail says
      // unexpected response and does not claim the device could not be contacted.
      _logger.LogError(
        "A device operation reported success without a payload ({Outcome}).",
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
        "Unrecognized device operation failure condition."),
    };
  }

  /// <summary>
  /// Maps the agent's failure reason to a status.
  /// </summary>
  protected ObjectResult MapRemoteFailure(DeviceOperationOutcome outcome)
  {
    var statusCode = outcome.Code switch
    {
      OperationFailureCode.NotFound => StatusCodes.Status404NotFound,
      OperationFailureCode.PermissionDenied => StatusCodes.Status403Forbidden,
      OperationFailureCode.InvalidInput => StatusCodes.Status400BadRequest,
      OperationFailureCode.DeviceFailure => StatusCodes.Status502BadGateway,
      OperationFailureCode.AlreadyExists
        or OperationFailureCode.DeviceBusy
        or OperationFailureCode.Unknown
        or OperationFailureCode.DeviceOffline => StatusCodes.Status409Conflict,
      _ => StatusCodes.Status409Conflict,
    };

    return Problem(
      detail: outcome.Reason,
      statusCode: statusCode,
      title: V1ProblemTitles.ForStatusCode(statusCode),
      extensions: new Dictionary<string, object?> { ["failureCode"] = outcome.Code });
  }
}
