using ControlR.Libraries.Api.Contracts.Constants;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptScheduleCreateRequestDto(
  [property: Required]
  [property: StringLength(DtoLimits.ScriptScheduleNameMaxLength, MinimumLength = 1)]
  string Name,
  Guid ScriptId,

  [property: Range(DtoLimits.ScriptScheduleIntervalMinutesMin, DtoLimits.ScriptScheduleIntervalMinutesMax)]
  int IntervalMinutes,

  [property: Range(DtoLimits.PwshCommandTimeoutSecondsMin, DtoLimits.PwshCommandTimeoutSecondsMax)]
  int TimeoutSeconds,
  bool IsEnabled,
  IReadOnlyList<ScriptScheduleTargetDto> Targets);
