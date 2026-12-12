namespace ControlR.Libraries.Api.Contracts.Enums;

// Persisted as a raw integer and sent over the API as a bare number, so the values must never be
// renumbered.
/// <summary>
/// The calendar unit a script schedule repeats on. The anchor supplies the minute, hour, weekday or
/// day of month, so the unit alone does not say when a run happens.
/// </summary>
public enum ScriptRepeatInterval
{
  Hourly = 0,
  Daily = 1,
  Weekly = 2,
  Monthly = 3
}
