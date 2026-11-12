namespace ControlR.Libraries.Api.Contracts.Enums;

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
  Unexpected = 8
}
