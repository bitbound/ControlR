namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record DependentSchedulesResponseDto
{
  public required IReadOnlyList<DependentScheduleDto> Items { get; init; }
}
