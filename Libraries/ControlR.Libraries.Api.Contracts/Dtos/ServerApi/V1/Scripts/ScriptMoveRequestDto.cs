namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// Moves a script into another folder. A null FolderId moves it to the tree root.
/// </summary>
public record ScriptMoveRequestDto(Guid? FolderId);
