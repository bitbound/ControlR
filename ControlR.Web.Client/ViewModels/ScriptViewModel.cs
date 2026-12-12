using ScriptsDtos = ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.Web.Client.ViewModels;

public class ScriptViewModel(ScriptsDtos.ScriptSummaryDto dto)
{
  /// <summary>
  /// The list endpoint omits bodies, so this stays null until the script is opened in the editor.
  /// </summary>
  public string? Content { get; set; }

  public DateTimeOffset CreatedAt { get; } = dto.CreatedAt;
  public string? Description { get; set; } = dto.Description;
  public Guid? FolderId { get; set; } = dto.FolderId;
  public bool HasUnsavedChanges { get; set; }
  public Guid Id { get; } = dto.Id;
  public string Name { get; set; } = dto.Name;
  public Guid? OwnerUserId { get; } = dto.OwnerUserId;

  /// <summary>
  /// The list endpoint omits this, so it stays null until the script is opened in the editor. There is no
  /// default, because only the author knows how long the work should take.
  /// </summary>
  public int? TimeoutSeconds { get; set; }
  public DateTimeOffset? UpdatedAt { get; set; } = dto.UpdatedAt;
}
