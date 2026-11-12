namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptScheduleUpdateRequestDto(
  string Name,
  Guid ScriptId,
  int IntervalMinutes,
  int TimeoutSeconds,
  bool IsEnabled,
  IReadOnlyList<ScriptScheduleTargetDto> Targets);
