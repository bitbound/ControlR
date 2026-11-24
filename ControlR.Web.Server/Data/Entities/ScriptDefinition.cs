using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A PowerShell script stored for a tenant and edited in the browser. A null
/// <see cref="FolderId"/> puts the script at the tree root.
/// </summary>
public class ScriptDefinition : TenantEntityBase
{

  /// <summary>
  /// Ceiling on the script body, enforced before binding rather than by the database. A Monaco
  /// buffer is free to type megabytes, and the server should refuse those before they reach Postgres.
  /// </summary>
  public const int MaxContentLength = 256 * 1024;
  public const int MaxDescriptionLength = 1_000;
  public const int MaxNameLength = 200;
  public const int MaxTimeoutSeconds = 86_400;
  public const int MinTimeoutSeconds = 1;

  public required string Content { get; set; }

  [StringLength(MaxDescriptionLength)]
  public string? Description { get; set; }
  public ScriptFolder? Folder { get; set; }
  public Guid? FolderId { get; set; }

  [StringLength(MaxNameLength)]
  public required string Name { get; set; }
  public AppUser? OwnerUser { get; set; }

  /// <summary>
  /// The user who owns this script, or null for the shared tenant library. A non-null value puts the
  /// script in that user's personal library.
  /// </summary>
  public Guid? OwnerUserId { get; set; }

  /// <summary>
  /// How long the script may run on a device before the agent stops it. The author sets it because only
  /// the author knows a sensible value for the work, bounded so a stray value cannot push the server's
  /// deadline out beyond any useful window. The server derives its own deadline from this value rather
  /// than trusting the agent to report back.
  /// </summary>
  public int TimeoutSeconds { get; set; } = 120;
  public DateTimeOffset? UpdatedAt { get; set; }
}
