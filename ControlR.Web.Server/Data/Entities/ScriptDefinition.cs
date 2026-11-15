using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A PowerShell script stored for a tenant and edited in the browser. A null
/// <see cref="FolderId"/> puts the script at the tree root. Nothing here has run yet; execution and
/// scheduling arrive with their own entities.
/// </summary>
public class ScriptDefinition : TenantEntityBase
{
  public const int MaxNameLength = 200;
  public const int MaxDescriptionLength = 1_000;

  /// <summary>
  /// Ceiling on the script body, enforced before binding rather than by the database. A Monaco
  /// buffer is free to type megabytes, and the server should refuse those before they reach Postgres.
  /// </summary>
  public const int MaxContentLength = 256 * 1024;

  [StringLength(MaxNameLength)]
  public required string Name { get; set; }

  [StringLength(MaxDescriptionLength)]
  public string? Description { get; set; }

  public required string Content { get; set; }

  public Guid? FolderId { get; set; }
  public ScriptFolder? Folder { get; set; }

  /// <summary>
  /// The user who owns this script, or null for the shared tenant library. A non-null value puts the
  /// script in that user's personal library.
  /// </summary>
  public Guid? OwnerUserId { get; set; }
  public AppUser? OwnerUser { get; set; }

  public DateTimeOffset? UpdatedAt { get; set; }
}
