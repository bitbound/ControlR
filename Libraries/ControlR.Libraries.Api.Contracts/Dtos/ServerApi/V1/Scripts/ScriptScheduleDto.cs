namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptScheduleDto(
  Guid Id,
  string Name,
  Guid ScriptId,
  int IntervalMinutes,
  bool CatchUpMissedRuns,
  bool IsEnabled,
  DateTimeOffset? NextRunAt,
  DateTimeOffset? LastRunAt,
  Guid CreatedById,
  DateTimeOffset CreatedAt,
  DateTimeOffset? UpdatedAt,
  IReadOnlyList<ScriptScheduleTargetDto> Targets)
{
  public override string ToString() => Name;
}
