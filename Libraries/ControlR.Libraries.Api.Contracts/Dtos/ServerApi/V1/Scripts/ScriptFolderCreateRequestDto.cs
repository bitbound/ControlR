namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptFolderCreateRequestDto(string Name, Guid? ParentId);
