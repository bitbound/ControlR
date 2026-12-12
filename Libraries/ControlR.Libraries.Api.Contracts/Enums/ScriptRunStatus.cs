namespace ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// Read from a run's device rows rather than stored. A run with any pending row is still in progress.
/// </summary>
public enum ScriptRunStatus
{
  InProgress = 0,
  Completed = 1,
  PartiallyCompleted = 2,
  Failed = 3
}
