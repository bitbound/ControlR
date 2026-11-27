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
  /// The agent reached the job in its queue after the cutoff had passed, so the script never ran.
  /// </summary>
  Expired = 6,

  /// <summary>
  /// Written when the row is created, before the dispatch is sent. The row's deadline ends this state
  /// if no result arrives.
  /// </summary>
  Pending = 9,

  /// <summary>
  /// The dispatch was sent to the device's connection. The agent has not reported back yet.
  /// </summary>
  Dispatched = 10
}
