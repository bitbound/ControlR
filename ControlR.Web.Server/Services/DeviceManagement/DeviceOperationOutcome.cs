namespace ControlR.Web.Server.Services.DeviceManagement;

using ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// The outcome of a value-less device operation. Only why it stopped is reported, because there is no
/// payload.
/// </summary>
/// <param name="Failure">
/// Which guard or agent condition ended the operation, or <see cref="DeviceOperationFailure.None" />
/// when it completed.
/// </param>
/// <param name="Reason">
/// Diagnostic text for a <see cref="DeviceOperationFailure.RemoteFailure" /> or an
/// <see cref="DeviceOperationFailure.Unexpected" /> failure. Null otherwise. Whether a caller surfaces
/// this in its response is the caller's decision.
/// </param>
public record DeviceOperationOutcome(DeviceOperationFailure Failure, string? Reason)
{
  /// <summary>
  /// Machine-readable reason for an agent
  /// <see cref="DeviceOperationFailure.RemoteFailure" />. <see cref="OperationFailureCode.Unknown" />
  /// otherwise, or from an agent that predates the field.
  /// </summary>
  public OperationFailureCode Code { get; init; } = OperationFailureCode.Unknown;

  public bool Succeeded => Failure is DeviceOperationFailure.None;
}
