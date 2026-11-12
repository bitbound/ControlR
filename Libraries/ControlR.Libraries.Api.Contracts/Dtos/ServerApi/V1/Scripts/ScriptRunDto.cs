
namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptRunDto(
  Guid Id,
  Guid ScheduleId,
  DateTimeOffset StartedAt,
  DateTimeOffset? FinishedAt,
  ScriptRunStatus Status,
  int TotalTargets,
  int CompletedCount,
  int FailedCount,
  int SkippedCount);
