namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// Creates a folder. <paramref name="Personal"/> places it in the caller's personal library, at the
/// root when <paramref name="ParentId"/> is null or under one of the caller's own folders. A personal
/// request under a parent owned by the tenant or another user is rejected with 400. Without the flag,
/// a parent's owner decides the library and the root defaults to the tenant library.
/// </summary>
public record ScriptFolderCreateRequestDto(string Name, Guid? ParentId, bool Personal = false);
