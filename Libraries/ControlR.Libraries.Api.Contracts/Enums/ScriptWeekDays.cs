namespace ControlR.Libraries.Api.Contracts.Enums;

// Persisted as a raw integer and sent over the API as a bare number, so the values must never be
// renumbered. Each bit is 1 << DayOfWeek, which the cadence relies on.
/// <summary>
/// The weekdays a weekly script schedule runs on, all at the anchor's time.
/// </summary>
[Flags]
public enum ScriptWeekDays
{
  None = 0,
  Sunday = 1,
  Monday = 2,
  Tuesday = 4,
  Wednesday = 8,
  Thursday = 16,
  Friday = 32,
  Saturday = 64,
  All = Sunday | Monday | Tuesday | Wednesday | Thursday | Friday | Saturday
}
