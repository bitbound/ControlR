namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptsResponseDto
{
  public required IReadOnlyList<ScriptSummaryDto> Items { get; init; }
}
