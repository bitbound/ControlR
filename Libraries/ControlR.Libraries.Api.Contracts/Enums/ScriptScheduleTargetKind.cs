namespace ControlR.Libraries.Api.Contracts.Enums;

// Persisted as a raw integer and sent over the API as a bare number, so the values must never be
// renumbered.
public enum ScriptScheduleTargetKind
{
  Device = 0,
  DeviceGroup = 1,
  Tag = 2,
  Customer = 3
}
