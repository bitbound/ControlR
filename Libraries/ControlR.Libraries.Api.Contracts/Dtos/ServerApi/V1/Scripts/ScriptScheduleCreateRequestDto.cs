namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptScheduleCreateRequestDto(
  string Name,
  Guid ScriptId,
  int IntervalMinutes,
  bool IsEnabled,
  IReadOnlyList<ScriptScheduleTargetDto> Targets,
  bool CatchUpMissedRuns = false);
