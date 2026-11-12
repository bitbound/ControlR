using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A node in a tenant's script folder tree. A null <see cref="ParentId"/> puts the folder at the
/// root. Folders hold no script text; scripts point at their folder, and a folder cannot be deleted
/// while anything is still inside it.
/// </summary>
public class ScriptFolder : TenantEntityBase
{
  public const int MaxNameLength = 100;

  [StringLength(MaxNameLength)]
  public required string Name { get; set; }

  public Guid? ParentId { get; set; }
  public ScriptFolder? Parent { get; set; }
  public List<ScriptFolder> Children { get; set; } = [];
  public List<ScriptDefinition> Scripts { get; set; } = [];
}
