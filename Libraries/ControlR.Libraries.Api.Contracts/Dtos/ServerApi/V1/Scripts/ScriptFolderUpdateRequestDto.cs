namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// Renames a folder, moves it, or both. A null <paramref name="ParentId"/> moves it to the root.
/// </summary>
public record ScriptFolderUpdateRequestDto(string Name, Guid? ParentId);
