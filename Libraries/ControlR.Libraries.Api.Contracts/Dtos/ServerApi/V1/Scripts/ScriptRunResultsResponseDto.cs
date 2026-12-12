namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptRunResultsResponseDto
{
  public required IReadOnlyList<ScriptRunResultDto> Items { get; init; }
  public required int TotalItems { get; init; }
}
