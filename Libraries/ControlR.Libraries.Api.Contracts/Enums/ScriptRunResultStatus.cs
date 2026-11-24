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
  NoResponse = 6,
  Canceled = 7,
  Unexpected = 8,
  Dispatched = 9,
  Running = 10
}
