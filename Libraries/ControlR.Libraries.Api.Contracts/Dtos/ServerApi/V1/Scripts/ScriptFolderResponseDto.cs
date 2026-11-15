namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptFolderResponseDto(
  Guid Id,
  string Name,
  Guid? ParentId,
  DateTimeOffset CreatedAt,
  Guid? OwnerUserId)
{
  public override string ToString() => Name;
}
