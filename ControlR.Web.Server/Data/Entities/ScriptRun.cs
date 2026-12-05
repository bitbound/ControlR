using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// One firing of a schedule. Its outcome is read from the device rows rather than stored here, so there
/// is no second copy for a writer to keep in step with them.
/// </summary>
public class ScriptRun : TenantEntityBase
{
  public List<ScriptRunResult> Results { get; set; } = [];
  public ScriptSchedule? Schedule { get; set; }
  public Guid ScheduleId { get; set; }

  /// <summary>
  /// The script this run fired for. A schedule repointed later cannot redirect a pending run to a
  /// different script. Null only after the definition was deleted, which history outlives.
  /// </summary>
  public ScriptDefinition? Script { get; set; }
  public Guid? ScriptId { get; set; }
  public DateTimeOffset StartedAt { get; set; }
}
