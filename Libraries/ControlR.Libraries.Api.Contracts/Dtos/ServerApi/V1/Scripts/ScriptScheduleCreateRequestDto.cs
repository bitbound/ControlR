using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.FilterSort;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptScheduleCreateRequestDto(
  [property: Required]
  [property: StringLength(DtoLimits.ScriptScheduleNameMaxLength, MinimumLength = 1)]
  string Name,
  Guid ScriptId,
  ScriptRepeatInterval RepeatInterval,
  DateTime StartAt,

  [property: Required]
  [property: StringLength(DtoLimits.ScriptScheduleTimeZoneIdMaxLength, MinimumLength = 1)]
  string TimeZoneId,
  bool IsEnabled,
  IReadOnlyList<ScriptScheduleTargetDto> Targets,
  bool CatchUpMissedRuns = false,
  FilterMatchMode TargetFilterMatchMode = FilterMatchMode.All,
  ScriptWeekDays? WeekDays = null);
