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
  /// How long the script may run on a device before the agent stops it. The author sets it because only
  /// the author knows a sensible value for the work. The server derives its own deadline from this value
  /// rather than trusting the agent to report back.
  /// </summary>
  public int TimeoutSeconds { get; set; } = DtoLimits.ScriptTimeoutSecondsDefault;
  public DateTimeOffset? UpdatedAt { get; set; }
}
