namespace ControlR.Libraries.Api.Contracts.Enums;

// Values are persisted as raw integers and travel over the API as bare numbers, so they must not be
// renumbered. Zero means Succeeded, so a result row has to assign Status explicitly rather than rely
// on the default, which would read as a success.
public enum ScriptRunResultStatus
{
  Succeeded = 0,
  Failed = 1,
  TimedOut = 2,
  DeviceOffline = 3,
  DeviceNotFound = 4,
  Unauthorized = 5,

  /// <summary>
  /// Dispatched and waiting on the device. The row's deadline is the only thing that ends this state
  /// without a result.
  /// </summary>
  Pending = 9
}
