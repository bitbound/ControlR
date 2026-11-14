namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// One firing of a schedule. The counters partition the devices that produced a result:
/// <c>SucceededCount + FailedCount + SkippedCount</c> never exceeds <see cref="TotalTargets"/>, and a
/// run is still in progress while the sum is below it. <c>SucceededCount</c> counts devices whose
/// result is <see cref="Enums.ScriptRunResultStatus.Succeeded"/>, which is distinct from the run-level
/// <see cref="ScriptRunStatus.Completed"/> meaning the run finished with nothing failed or skipped.
/// </summary>
public record ScriptRunDto(
  Guid Id,
  Guid ScheduleId,
  DateTimeOffset StartedAt,
  DateTimeOffset? FinishedAt,
  ScriptRunStatus Status,
  int TotalTargets,
  int SucceededCount,
  int FailedCount,
  int SkippedCount);
