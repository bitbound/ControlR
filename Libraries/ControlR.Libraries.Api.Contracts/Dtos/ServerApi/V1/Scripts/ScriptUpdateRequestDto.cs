namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptUpdateRequestDto(
  string Name,
  string? Description,
  string Content,
  Guid? FolderId);
