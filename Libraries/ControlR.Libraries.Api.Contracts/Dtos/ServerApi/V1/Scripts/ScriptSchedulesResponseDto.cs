namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptSchedulesResponseDto
{
  public required IReadOnlyList<ScriptScheduleDto> Items { get; init; }
}
