using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A PowerShell script stored for a tenant and edited in the browser. A null
/// <see cref="FolderId"/> puts the script at the tree root.
/// </summary>
public class ScriptDefinition : TenantEntityBase
{
  public required string Content { get; set; }

  [StringLength(DtoLimits.ScriptDescriptionMaxLength)]
  public string? Description { get; set; }
  public ScriptFolder? Folder { get; set; }
  public Guid? FolderId { get; set; }

  [StringLength(DtoLimits.ScriptNameMaxLength)]
  public required string Name { get; set; }
  public AppUser? OwnerUser { get; set; }

  /// <summary>
  /// The user who owns this script, or null for the shared tenant library. A non-null value puts the
  /// script in that user's personal library.
  /// </summary>
  public Guid? OwnerUserId { get; set; }

  /// <summary>
  /// How long the script may run on a device before the agent stops it. Only the author knows a sensible
  /// value for the work, so nothing in the code supplies one and the create and update paths require it.
  /// The column itself still defaults to 120, which is what <c>AsyncScriptDispatch</c> left behind for the
  /// rows that existed before the value became required. The bounds are enforced where the value is accepted,
  /// in the create and update request DTOs and in ScriptsController's own validation, rather than here. EF
  /// Core does not evaluate attributes on save, so a range on this property would read as a guard while
  /// letting any value through to the column.
  /// </summary>
  public int TimeoutSeconds { get; set; }
  public DateTimeOffset? UpdatedAt { get; set; }
}
