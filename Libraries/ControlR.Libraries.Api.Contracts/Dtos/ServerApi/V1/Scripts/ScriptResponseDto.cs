namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptResponseDto(
  Guid Id,
  string Name,
  string? Description,
  string Content,
  Guid? FolderId,
  DateTimeOffset CreatedAt,
  DateTimeOffset? UpdatedAt,
  Guid? OwnerUserId)
{
  public override string ToString() => Name;
}
