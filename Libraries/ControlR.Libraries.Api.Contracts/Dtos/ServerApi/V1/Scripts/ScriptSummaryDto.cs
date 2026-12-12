namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// A script as the library list shows it. The body is deliberately absent; a tenant can hold hundreds
/// of scripts and the tree only needs to know they exist. Fetch one script to get its content.
/// </summary>
public record ScriptSummaryDto(
  Guid Id,
  string Name,
  string? Description,
  Guid? FolderId,
  DateTimeOffset CreatedAt,
  DateTimeOffset? UpdatedAt,
  Guid? OwnerUserId)
{
  public override string ToString() => Name;
}
