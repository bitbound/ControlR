namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// Creates a folder. <paramref name="Personal"/> is only consulted when <paramref name="ParentId"/>
/// is null. A parent's owner decides the library for a folder nested under it. At the root the flag
/// picks the caller's personal library over the tenant library.
/// </summary>
public record ScriptFolderCreateRequestDto(string Name, Guid? ParentId, bool Personal = false);
