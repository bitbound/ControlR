using ControlR.Libraries.Api.Contracts.FilterSort;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptScheduleDto(
  Guid Id,
  string Name,
  Guid ScriptId,
  ScriptRepeatInterval RepeatInterval,
  DateTime StartAt,
  string TimeZoneId,
  bool IsEnabled,
  DateTimeOffset? NextRunAt,
  DateTimeOffset? LastRunAt,
  Guid CreatedById,
  DateTimeOffset CreatedAt,
  DateTimeOffset? UpdatedAt,
  IReadOnlyList<ScriptScheduleTargetDto> Targets,
  bool CatchUpMissedRuns,
  FilterMatchMode TargetFilterMatchMode,
  ScriptWeekDays? WeekDays = null)
{
  public override string ToString() => Name;
}
