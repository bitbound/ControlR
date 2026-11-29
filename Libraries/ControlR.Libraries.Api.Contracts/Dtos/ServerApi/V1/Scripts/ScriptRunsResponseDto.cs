namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptRunsResponseDto
{
  public required IReadOnlyList<ScriptRunDto> Items { get; init; }
  public int TotalItems { get; init; }
}
