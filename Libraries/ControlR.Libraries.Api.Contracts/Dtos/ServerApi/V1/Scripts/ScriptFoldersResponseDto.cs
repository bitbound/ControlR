namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// The whole tree flat. The client assembles the hierarchy from <see cref="ScriptFolderResponseDto.ParentId"/>,
/// which keeps this endpoint one query and makes a drag-drop move a single call.
/// </summary>
public record ScriptFoldersResponseDto
{
  public required IReadOnlyList<ScriptFolderResponseDto> Items { get; init; }
}
