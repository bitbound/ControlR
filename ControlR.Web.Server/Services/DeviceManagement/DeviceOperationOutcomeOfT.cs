
namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// The outcome of one device operation. One shape covers every operation, so the caller never learns
/// which status code the operation maps to.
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
/// <param name="Value">
/// The operation's payload. Null whenever <paramref name="Failure" /> is not
/// <see cref="DeviceOperationFailure.None" />.
/// </param>
public sealed record DeviceOperationOutcome<TValue>(DeviceOperationFailure Failure, string? Reason, TValue? Value)
  : DeviceOperationOutcome(Failure, Reason);
